using Npgsql;
using TrackNet.Gps;
using TrackNet.Gps.Messaging;
using Vitex.Messages;

namespace TrackNet.Collectors.Automate;

/// <summary>Stores controller messages only; never creates or writes GPS positions.</summary>
public sealed class AutomatePersistence(NpgsqlDataSource source)
{
    public async Task Initialize(CancellationToken ct)
    {
        await using var connection = await source.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        await using var command = new NpgsqlCommand("""
            SELECT pg_advisory_xact_lock(174829, 1);
            ALTER TABLE public.module ADD COLUMN IF NOT EXISTS manufacturer varchar(200);
            ALTER TABLE public.module ADD COLUMN IF NOT EXISTS device_name varchar(200);
            ALTER TABLE public.module ADD COLUMN IF NOT EXISTS accept_data boolean NOT NULL DEFAULT true;
            """, connection, transaction);
        await command.ExecuteNonQueryAsync(ct);
        await transaction.CommitAsync(ct);
    }

    public async Task Receive(GpsDevice device, DevicePacket packet, TimeZoneInfo deviceZone, CancellationToken ct)
    {
        if (packet.DeviceId != CollectorMessaging.DeviceKey(AutomateReceiver.Protocol, device.ModuleId))
            throw new InvalidDataException("Automate message recipient mismatch.");
        var json = MessageProtocol.Serialize(packet, incoming: true);
        await using var connection = await source.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        // Same row lock as module edits/disable. Check the passport again before committing data.
        await using (var allowed = new NpgsqlCommand("""
            SELECT id FROM public.module
            WHERE id=@id AND accept_data AND manufacturer=@manufacturer
                AND device_name=@name AND serial_no=@serial
            FOR UPDATE
            """, connection, transaction))
        {
            allowed.Parameters.AddWithValue("id", device.ModuleId);
            allowed.Parameters.AddWithValue("manufacturer", device.Identity.Manufacturer!);
            allowed.Parameters.AddWithValue("name", device.Identity.DeviceName!);
            allowed.Parameters.AddWithValue("serial", device.Identity.Value);
            if (await allowed.ExecuteScalarAsync(ct) == null)
                throw new InvalidDataException("Automate module disabled, removed or reassigned.");
        }
        await PostgresDeviceMessageStore.InsertIncoming(connection, transaction, packet, json, ct);
        if (packet.Messages.OfType<EventMessage>().Any(message => message.Code == "automate.status"))
        {
            await using var update = new NpgsqlCommand("UPDATE public.module SET update_time=@time WHERE id=@id", connection, transaction);
            update.Parameters.AddWithValue("time", TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, deviceZone).DateTime);
            update.Parameters.AddWithValue("id", device.ModuleId);
            await update.ExecuteNonQueryAsync(ct);
        }
        await transaction.CommitAsync(ct);
    }
}
