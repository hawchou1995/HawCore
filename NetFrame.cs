using System;
using System.Collections.Generic;
using System.Text;

namespace HawCore;

// SNet wire frame: 2-byte key 0xFFFD + 4-byte magic "HAWC" + MessageEnvelope JSON.
// Key 0xFFFE + "CMPL" is CombatPanel v8 and is never claimed here.
public static class HawNetFrame
{
    public const ushort Key = 0xFFFD;
    public const int HeaderBytes = 6;
    private static readonly byte[] Magic = Encoding.ASCII.GetBytes("HAWC");

    public static byte[] Wrap(MessageEnvelope envelope)
    {
        var payload = envelope.Encode();
        var frame = new byte[HeaderBytes + payload.Length];
        frame[0] = 0xFD;
        frame[1] = 0xFF;
        Buffer.BlockCopy(Magic, 0, frame, 2, Magic.Length);
        Buffer.BlockCopy(payload, 0, frame, HeaderBytes, payload.Length);
        return frame;
    }

    public static bool LooksLikeHaw(byte[] buffer, int length)
    {
        if (buffer == null || length < HeaderBytes || buffer.Length < length)
        {
            return false;
        }
        if (buffer[0] != 0xFD || buffer[1] != 0xFF)
        {
            return false;
        }
        for (var i = 0; i < Magic.Length; i++)
        {
            if (buffer[2 + i] != Magic[i])
            {
                return false;
            }
        }
        return true;
    }

    public static bool Unwrap(byte[] frame, int length, out MessageEnvelope envelope)
    {
        envelope = default;
        if (!LooksLikeHaw(frame, length))
        {
            return false;
        }
        try
        {
            var body = new byte[length - HeaderBytes];
            Buffer.BlockCopy(frame, HeaderBytes, body, 0, body.Length);
            envelope = MessageEnvelope.Decode(body);
            return true;
        }
        catch
        {
            return false;
        }
    }
}

public static class HawHandshakeWire
{
    public const string HelloType = "handshake.hello";
    public const string AckType = "handshake.ack";
    public const string ReadyType = "handshake.ready";

    public static MessageEnvelope HelloEnvelope(HandshakeHello hello, string round, string sender, long seq)
        => new MessageEnvelope(Protocol.Version, Protocol.HawCoreNamespace, HelloType, round, sender, seq, 0, EncodeHello(hello));

    public static byte[] EncodeHello(HandshakeHello hello)
    {
        var builder = new StringBuilder();
        builder.Append(hello.Sender ?? string.Empty).Append('|');
        var majors = hello.Majors ?? Array.Empty<int>();
        for (var i = 0; i < majors.Count; i++)
        {
            if (i > 0) builder.Append(',');
            builder.Append(majors[i]);
        }
        builder.Append('#');
        var minors = hello.Minors ?? Array.Empty<int>();
        for (var i = 0; i < minors.Count; i++)
        {
            if (i > 0) builder.Append(',');
            builder.Append(minors[i]);
        }
        return Encoding.UTF8.GetBytes(builder.ToString());
    }

    public static bool TryReadHello(MessageEnvelope envelope, out HandshakeHello hello)
    {
        hello = default;
        if (envelope.Type != HelloType || envelope.Payload == null || envelope.Payload.Length == 0)
        {
            return false;
        }
        try
        {
            var text = Encoding.UTF8.GetString(envelope.Payload);
            var bar = text.IndexOf('|');
            var hash = text.IndexOf('#');
            if (bar < 0 || hash < bar)
            {
                return false;
            }
            var sender = text.Substring(0, bar);
            var majors = ParseInts(text.Substring(bar + 1, hash - bar - 1));
            var minors = ParseInts(text.Substring(hash + 1));
            if (string.IsNullOrWhiteSpace(sender) || majors.Count == 0 || minors.Count == 0)
            {
                return false;
            }
            hello = new HandshakeHello(majors, minors, sender);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static MessageEnvelope AckEnvelope(HandshakeAck ack, string round, string sender, long seq)
        => AckEnvelope(ack, round, sender, seq, 0L);

    internal static MessageEnvelope AckEnvelope(HandshakeAck ack, string round, string sender, long seq, long sessionToken)
        => new MessageEnvelope(Protocol.Version, Protocol.HawCoreNamespace, AckType,
            round ?? string.Empty, sender ?? string.Empty, seq, sessionToken,
            Encoding.UTF8.GetBytes((ack.Accepted ? "1" : "0") + (char)31 + ack.Major + (char)31 + ack.Minor + (char)31 + (ack.Round ?? string.Empty) + (char)31 + (ack.Sender ?? string.Empty)));

    public static bool TryReadAck(MessageEnvelope envelope, out HandshakeAck ack)
    {
        ack = default;
        if (envelope.Type != AckType || envelope.Payload == null || envelope.Payload.Length == 0) return false;
        var parts = Encoding.UTF8.GetString(envelope.Payload).Split('');
        if (parts.Length != 5 || (parts[0] != "0" && parts[0] != "1")) return false;
        if (!int.TryParse(parts[1], out var major) || !int.TryParse(parts[2], out var minor)) return false;
        ack = new HandshakeAck(parts[0] == "1", major, minor, parts[3], parts[4]);
        return true;
    }

    public static MessageEnvelope ReadyEnvelope(HandshakeReady ready, string round, string sender, long seq)
        => new MessageEnvelope(Protocol.Version, Protocol.HawCoreNamespace, ReadyType,
            round ?? string.Empty, sender ?? string.Empty, seq, 0,
            Encoding.UTF8.GetBytes((ready.Round ?? string.Empty) + "" + (ready.Sender ?? string.Empty)));

    public static bool TryReadReady(MessageEnvelope envelope, out HandshakeReady ready)
    {
        ready = default;
        if (envelope.Type != ReadyType || envelope.Payload == null || envelope.Payload.Length == 0) return false;
        var parts = Encoding.UTF8.GetString(envelope.Payload).Split('');
        if (parts.Length != 2 || string.IsNullOrWhiteSpace(parts[0]) || string.IsNullOrWhiteSpace(parts[1])) return false;
        ready = new HandshakeReady(parts[0], parts[1]);
        return true;
    }

    private static List<int> ParseInts(string text)
    {
        var result = new List<int>();
        if (string.IsNullOrEmpty(text)) return result;
        foreach (var part in text.Split(','))
        {
            if (int.TryParse(part, out var value)) result.Add(value);
        }
        return result;
    }
}
