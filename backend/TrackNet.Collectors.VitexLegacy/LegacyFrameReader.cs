using System.Buffers.Binary;
using Microsoft.Extensions.Logging;

namespace TrackNet.Collectors.VitexLegacy;

/// <summary>Reads one frame without logging the configuration's password or APN.</summary>
internal sealed class LegacyFrameReader(Stream stream, ILogger logger, string connectionId)
{
    private const int MaxDiscardedBytes = 4096;
    private readonly byte[] buffer = new byte[LegacyPacket.MaxBody + 3];
    private int buffered;

    public async Task<LegacyPacket> Read(CancellationToken ct)
    {
        var stage = "marker";
        var expected = 1;
        var discarded = 0;
        var started = buffered > 0;
        uint? uid = null;
        byte? number = null;
        byte? type = null;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (started) deadline.CancelAfter(TimeSpan.FromSeconds(5));

        int Received() => stage switch
        {
            "length" => Math.Max(0, buffered - 1),
            "body" => Math.Max(0, buffered - 3),
            _ => buffered
        };

        async Task Fill(int required)
        {
            while (buffered < required)
            {
                var count = await stream.ReadAsync(buffer.AsMemory(buffered, required - buffered),
                    started ? deadline.Token : ct);
                if (count == 0) throw new EndOfStreamException();
                buffered += count;
                if (!started)
                {
                    started = true;
                    deadline.CancelAfter(TimeSpan.FromSeconds(5));
                }
                logger.LogTrace("Legacy {ConnectionId}: receive {Stage}, {Received}/{Expected} bytes",
                    connectionId, stage, Received(), expected);
            }
        }

        void SkipGarbage(int count)
        {
            discarded += count;
            Consume(count);
            if (discarded > MaxDiscardedBytes)
                throw new InvalidDataException($"Legacy resynchronization limit exceeded: more than {MaxDiscardedBytes} discarded bytes.");
        }

        try
        {
            while (true)
            {
                deadline.Token.ThrowIfCancellationRequested();
                stage = "marker";
                expected = 1;
                await Fill(1);
                var marker = Array.IndexOf(buffer, (byte)0xd7, 0, buffered);
                if (marker != 0)
                {
                    var count = marker < 0 ? buffered : marker;
                    logger.LogDebug("Legacy {ConnectionId}: skipped {Count} non-marker bytes; searching for 0xD7", connectionId, count);
                    SkipGarbage(count);
                    continue;
                }

                logger.LogDebug("Legacy {ConnectionId}: marker 0xD7", connectionId);
                stage = "length";
                expected = 2;
                await Fill(3);
                var size = BinaryPrimitives.ReadUInt16BigEndian(buffer.AsSpan(1));
                logger.LogDebug("Legacy {ConnectionId}: body length {Length}", connectionId, size);
                if (size < 8 || size > LegacyPacket.MaxBody)
                {
                    logger.LogWarning("Legacy {ConnectionId}: rejected at length: {Length}; expected 8..{Maximum}; searching for next 0xD7",
                        connectionId, size, LegacyPacket.MaxBody);
                    SkipGarbage(1);
                    continue;
                }

                stage = "body";
                expected = size;
                await Fill(size + 3);
                var body = buffer.AsSpan(3, size).ToArray();
                var receivedCrc = BinaryPrimitives.ReadUInt16BigEndian(body.AsSpan(size - 2));
                var calculatedCrc = LegacyPacket.Crc(body.AsSpan(0, size - 2));
                if (receivedCrc != calculatedCrc)
                {
                    logger.LogWarning("Legacy {ConnectionId}: Invalid legacy CRC: received 0x{ReceivedCrc:X4}, calculated 0x{CalculatedCrc:X4}; searching for next 0xD7",
                        connectionId, receivedCrc, calculatedCrc);
                    // Keep every other byte: a damaged length may have swallowed a valid next frame.
                    SkipGarbage(1);
                    continue;
                }

                stage = "decode";
                uid = body[1] == 0x07 ? null : BinaryPrimitives.ReadUInt32BigEndian(body.AsSpan(2));
                number = body[0];
                type = body[1];
                LogFields(body, logger, connectionId);
                var packet = LegacyPacket.Decode(body);
                Consume(size + 3);
                if (discarded > 0)
                    logger.LogInformation("Legacy {ConnectionId}: frame recovered after discarding {Discarded} bytes", connectionId, discarded);
                logger.LogDebug("Legacy {ConnectionId}: decoded UID {Uid}, packet {Number}, type 0x{Type:X2}",
                    connectionId, packet.Uid, packet.Number, packet.Type);
                return packet;
            }
        }
        catch (InvalidDataException ex)
        {
            // CRC-valid application errors are not treated as noise and must never receive ACK.
            logger.LogWarning("Legacy {ConnectionId}: rejected at {Stage}: {Reason}; UID {Uid}, packet {Number}, type {Type}",
                connectionId, stage, ex.Message, uid, number, type);
            throw;
        }
        catch (EndOfStreamException)
        {
            logger.LogDebug("Legacy {ConnectionId}: peer disconnected at {Stage}, received {Received}/{Expected} bytes",
                connectionId, stage, Received(), expected);
            throw;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("Legacy {ConnectionId}: frame timeout at {Stage}, received {Received}/{Expected} bytes (5 seconds)",
                connectionId, stage, Received(), expected);
            throw;
        }
        catch (IOException ex)
        {
            logger.LogDebug("Legacy {ConnectionId}: transport interrupted at {Stage}, received {Received}/{Expected} bytes, exception {ExceptionType}",
                connectionId, stage, Received(), expected, ex.GetType().Name);
            throw;
        }
    }

    private void Consume(int count)
    {
        buffer.AsSpan(count, buffered - count).CopyTo(buffer);
        buffered -= count;
    }

    private static void LogFields(byte[] body, ILogger logger, string connectionId)
    {
        if (!logger.IsEnabled(LogLevel.Debug)) return;
        var receivedCrc = BinaryPrimitives.ReadUInt16BigEndian(body.AsSpan(body.Length - 2));
        var calculatedCrc = LegacyPacket.Crc(body.AsSpan(0, body.Length - 2));
        logger.LogDebug("Legacy {ConnectionId}: CRC received 0x{ReceivedCrc:X4}, calculated 0x{CalculatedCrc:X4}, matches {Matches}",
            connectionId, receivedCrc, calculatedCrc, receivedCrc == calculatedCrc);
        if (receivedCrc != calculatedCrc) return;
        if (body[1] == 0x07)
        {
            logger.LogDebug("Legacy {ConnectionId}: UID-less SYNC ACK, packet {Number}, calendar length {Length}",
                connectionId, body[0], body.Length - 4);
            return;
        }

        var uid = BinaryPrimitives.ReadUInt32BigEndian(body.AsSpan(2));
        var payload = body.AsSpan(6, body.Length - 8);
        logger.LogDebug("Legacy {ConnectionId}: UID {Uid}, packet {Number}, type 0x{Type:X2}, payload length {PayloadLength}",
            connectionId, uid, body[0], body[1], payload.Length);
        if (body[1] == 0x0d && payload.Length >= 4)
        {
            var hardware = BinaryPrimitives.ReadUInt16BigEndian(payload);
            var firmware = BinaryPrimitives.ReadUInt16BigEndian(payload[2..]);
            var versionOffset = firmware >= 0x253 ? 22 : 4;
            int? version = payload.Length > versionOffset ? payload[versionOffset] : null;
            logger.LogDebug("Legacy {ConnectionId}: configuration HW 0x{Hardware:X4}, FW 0x{Firmware:X4}, version {Version}, version offset {Offset}, has IMEI block {HasImei}",
                connectionId, hardware, firmware, version, versionOffset, firmware >= 0x253);
        }
        else if (body[1] == 0x12 && payload.Length >= 21)
        {
            logger.LogDebug("Legacy {ConnectionId}: GPS version {Version}, UTC calendar {Year}-{Month}-{Day} {Hour}:{Minute}:{Second}, speed {Speed}, direction {Direction}, satellites {Satellites}",
                connectionId, payload[0], 2000 + payload[3], payload[4], payload[5], payload[6], payload[7], payload[8],
                payload[17], BinaryPrimitives.ReadUInt16BigEndian(payload[18..]), payload[20]);
        }
    }
}
