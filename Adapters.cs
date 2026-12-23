using System;

namespace HawCore;

public static class CombatPanelV8Adapter
{
    public const string Namespace = Protocol.CombatPanelNamespace;
    public const string Type = "v8";

    public static MessageEnvelope Wrap(byte[] bytes, string round, string sender, long seq)
    {
        if (bytes is null)
        {
            throw new ArgumentNullException(nameof(bytes));
        }

        return new MessageEnvelope(Protocol.Version, Namespace, Type, round, sender, seq, 0, Copy(bytes));
    }

    public static byte[] Unwrap(MessageEnvelope envelope)
    {
        var payload = envelope.Payload;
        return payload is null ? Array.Empty<byte>() : Copy(payload);
    }

    private static byte[] Copy(byte[] source)
    {
        var copy = new byte[source.Length];
        Buffer.BlockCopy(source, 0, copy, 0, source.Length);
        return copy;
    }
}
