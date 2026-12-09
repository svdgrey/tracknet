using Npgsql;
using NpgsqlTypes;
using Vitex.Messages;

namespace TrackNet.Gps.Messaging;

/// <summary>Durable queues. PostgreSQL's clock and lease tokens fence concurrent collectors.</summary>
public sealed class PostgresDeviceMessageStore(NpgsqlDataSource source) : IDeviceMessageStore
{
    public async Task Initialize(CancellationToken ct)
    {
        await using var connection = await source.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        await using (var guard = new NpgsqlCommand("SELECT pg_advisory_xact_lock(827463921)", connection, transaction))
            await guard.ExecuteNonQueryAsync(ct);
        using var stream = typeof(PostgresDeviceMessageStore).Assembly.GetManifestResourceStream("TrackNet.Gps.Messaging.Schema.sql")!;
        using var reader = new StreamReader(stream);
        await using var command = new NpgsqlCommand(await reader.ReadToEndAsync(ct), connection, transaction);
        await command.ExecuteNonQueryAsync(ct);
        await transaction.CommitAsync(ct);
    }

    public async Task Enqueue(DevicePacket packet, DateTimeOffset expiresAt, CancellationToken ct)
    {
        var json = MessageProtocol.Serialize(packet, incoming: false);
        var id = packet.Messages[0].Id;
        await using var command = source.CreateCommand("""
            INSERT INTO public.tracknet_device_outbox(id,device_id,payload,state,expires_at)
            VALUES(@id,@device,@payload,'Queued',@expires)
            ON CONFLICT(id) DO UPDATE SET id=EXCLUDED.id
            WHERE tracknet_device_outbox.payload=EXCLUDED.payload AND tracknet_device_outbox.expires_at=EXCLUDED.expires_at
            RETURNING id
            """);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("device", packet.DeviceId);
        command.Parameters.AddWithValue("payload", NpgsqlDbType.Jsonb, json);
        command.Parameters.AddWithValue("expires", expiresAt.UtcDateTime);
        if (await command.ExecuteScalarAsync(ct) == null)
            throw new InvalidDataException("Command ID already belongs to a different request.");
    }

    public async Task<QueuedCommand?> Find(Guid commandId, CancellationToken ct)
    {
        await using var command = source.CreateCommand("SELECT id,device_id,payload::text,expires_at,state,attempts,error_code FROM public.tracknet_device_outbox WHERE id=@id");
        command.Parameters.AddWithValue("id", commandId);
        await using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? ReadCommand(reader) : null;
    }

    public async Task<CommandLease?> Claim(string deviceId, TimeSpan leaseTime, CancellationToken ct)
    {
        ValidateLease(leaseTime);
        await using var connection = await source.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        // The same module may reconnect before the old socket has finished closing.
        await using (var guard = new NpgsqlCommand("SELECT pg_try_advisory_xact_lock(hashtextextended(@device,827463922))", connection, transaction))
        {
            guard.Parameters.AddWithValue("device", deviceId);
            if (!Equals(await guard.ExecuteScalarAsync(ct), true)) return null;
        }
        await using (var recover = new NpgsqlCommand("""
            UPDATE public.tracknet_device_outbox SET state='Unknown',error_code='lease-expired',lease_token=NULL,lease_until=NULL,updated_at=clock_timestamp()
            WHERE device_id=@device AND state='Sending' AND lease_until<=clock_timestamp();
            UPDATE public.tracknet_device_outbox SET state='Expired',updated_at=clock_timestamp()
            WHERE device_id=@device AND state='Queued' AND expires_at<=clock_timestamp();
            """, connection, transaction))
        {
            recover.Parameters.AddWithValue("device", deviceId);
            await recover.ExecuteNonQueryAsync(ct);
        }
        var token = Guid.NewGuid();
        await using var command = new NpgsqlCommand("""
            UPDATE public.tracknet_device_outbox SET state='Sending',attempts=attempts+1,
                lease_token=@token,lease_until=clock_timestamp()+@duration,error_code=NULL,updated_at=clock_timestamp()
            WHERE id=(SELECT id FROM public.tracknet_device_outbox
                WHERE device_id=@device AND state='Queued' AND expires_at>clock_timestamp()
                AND NOT EXISTS(SELECT 1 FROM public.tracknet_device_outbox WHERE device_id=@device AND state='Sending')
                ORDER BY created_at,id LIMIT 1 FOR UPDATE SKIP LOCKED)
            RETURNING id,device_id,payload::text,expires_at,state,attempts,error_code
            """, connection, transaction);
        command.Parameters.AddWithValue("device", deviceId);
        command.Parameters.AddWithValue("token", token);
        command.Parameters.AddWithValue("duration", leaseTime);
        QueuedCommand? item;
        await using (var reader = await command.ExecuteReaderAsync(ct))
            item = await reader.ReadAsync(ct) ? ReadCommand(reader) : null;
        await transaction.CommitAsync(ct);
        return item == null ? null : new(item, token);
    }

    public async Task<bool> Renew(CommandLease lease, TimeSpan leaseTime, CancellationToken ct)
    {
        ValidateLease(leaseTime);
        await using var command = source.CreateCommand("""
            UPDATE public.tracknet_device_outbox SET lease_until=clock_timestamp()+@duration
            WHERE id=@id AND lease_token=@token AND state='Sending' AND lease_until>clock_timestamp()
            """);
        LeaseParameters(command, lease);
        command.Parameters.AddWithValue("duration", leaseTime);
        return await command.ExecuteNonQueryAsync(ct) == 1;
    }

    public async Task<bool> Finish(CommandLease lease, DeliveryState state, string? errorCode, CancellationToken ct)
    {
        if (state is not (DeliveryState.Queued or DeliveryState.Failed or DeliveryState.Unknown))
            throw new ArgumentException("A final device result must use Complete.", nameof(state));
        await using var command = source.CreateCommand(FinishSql);
        FinishParameters(command, lease, state, errorCode);
        return await command.ExecuteNonQueryAsync(ct) == 1;
    }

    public async Task<bool> Complete(CommandLease lease, DevicePacket response, CancellationToken ct)
    {
        var result = response.Messages.OfType<ResultMessage>().Single();
        if (response.DeviceId != lease.Command.DeviceId || result.RequestId != lease.Command.Id
            || result.Level != AcknowledgementLevel.Device || result.Status is not (DeviceResultStatus.Completed or DeviceResultStatus.Failed))
            throw new InvalidDataException("Uncorrelated command result.");
        var json = MessageProtocol.Serialize(response, incoming: true);
        await using var connection = await source.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        await using var finish = new NpgsqlCommand(FinishSql, connection, transaction);
        FinishParameters(finish, lease, result.Status == DeviceResultStatus.Completed ? DeliveryState.Completed : DeliveryState.Failed, result.ErrorCode);
        if (await finish.ExecuteNonQueryAsync(ct) != 1) return false;
        await InsertIncoming(connection, transaction, response, json, ct);
        await transaction.CommitAsync(ct);
        return true;
    }

    public async Task Receive(DevicePacket packet, CancellationToken ct)
    {
        var json = MessageProtocol.Serialize(packet, incoming: true);
        await using var connection = await source.OpenConnectionAsync(ct);
        await InsertIncoming(connection, null, packet, json, ct);
    }

    public async Task<IncomingLease?> ClaimIncoming(TimeSpan leaseTime, CancellationToken ct)
    {
        ValidateLease(leaseTime);
        var token = Guid.NewGuid();
        await using var command = source.CreateCommand("""
            UPDATE public.tracknet_device_inbox SET lease_token=@token,lease_until=clock_timestamp()+@duration
            WHERE id=(SELECT id FROM public.tracknet_device_inbox
                WHERE processed_at IS NULL AND (lease_until IS NULL OR lease_until<=clock_timestamp())
                ORDER BY received_at,id LIMIT 1 FOR UPDATE SKIP LOCKED)
            RETURNING payload::text
            """);
        command.Parameters.AddWithValue("token", token);
        command.Parameters.AddWithValue("duration", leaseTime);
        var json = await command.ExecuteScalarAsync(ct) as string;
        return json == null ? null : new(MessageProtocol.Deserialize(json, incoming: true), token);
    }

    public async Task<bool> CompleteIncoming(IncomingLease lease, CancellationToken ct)
    {
        await using var command = source.CreateCommand("""
            UPDATE public.tracknet_device_inbox SET processed_at=clock_timestamp(),lease_token=NULL,lease_until=NULL
            WHERE id=@id AND lease_token=@token AND processed_at IS NULL AND lease_until>clock_timestamp()
            """);
        command.Parameters.AddWithValue("id", lease.Packet.Id);
        command.Parameters.AddWithValue("token", lease.Token);
        return await command.ExecuteNonQueryAsync(ct) == 1;
    }

    private const string FinishSql = """
        UPDATE public.tracknet_device_outbox SET state=@state,error_code=@error,lease_token=NULL,lease_until=NULL,updated_at=clock_timestamp()
        WHERE id=@id AND lease_token=@token AND state='Sending' AND lease_until>clock_timestamp()
        """;

    internal static async Task InsertIncoming(NpgsqlConnection connection, NpgsqlTransaction? transaction, DevicePacket packet, string json, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("""
            INSERT INTO public.tracknet_device_inbox(id,device_id,payload) VALUES(@id,@device,@payload)
            ON CONFLICT(id) DO UPDATE SET id=EXCLUDED.id WHERE tracknet_device_inbox.payload=EXCLUDED.payload
            RETURNING id
            """, connection, transaction);
        command.Parameters.AddWithValue("id", packet.Id);
        command.Parameters.AddWithValue("device", packet.DeviceId);
        command.Parameters.AddWithValue("payload", NpgsqlDbType.Jsonb, json);
        if (await command.ExecuteScalarAsync(ct) == null) throw new InvalidDataException("Incoming ID reused with a different payload.");
    }

    private static QueuedCommand ReadCommand(NpgsqlDataReader reader) => new(reader.GetGuid(0), reader.GetString(1), reader.GetString(2),
        new DateTimeOffset(reader.GetDateTime(3)), Enum.Parse<DeliveryState>(reader.GetString(4)), reader.GetInt32(5), reader.IsDBNull(6) ? null : reader.GetString(6));

    private static void LeaseParameters(NpgsqlCommand command, CommandLease lease)
    {
        command.Parameters.AddWithValue("id", lease.Command.Id);
        command.Parameters.AddWithValue("token", lease.Token);
    }

    private static void FinishParameters(NpgsqlCommand command, CommandLease lease, DeliveryState state, string? error)
    {
        LeaseParameters(command, lease);
        command.Parameters.AddWithValue("state", state.ToString());
        command.Parameters.AddWithValue("error", NpgsqlDbType.Text, (object?)error ?? DBNull.Value);
    }

    private static void ValidateLease(TimeSpan duration)
    {
        if (duration <= TimeSpan.Zero || duration > TimeSpan.FromDays(1)) throw new ArgumentOutOfRangeException(nameof(duration));
    }
}
