using System;
using System.Collections.Generic;
using System.Linq;

namespace HawCore;

public static class HawHandshake
{
    public static HandshakeResult Negotiate(HawVersion local, HawVersion remote)
    {
        if (local.Major <= 0 || local.Major != remote.Major)
        {
            return new HandshakeResult(false, default);
        }

        var minor = Math.Min(local.Minor, remote.Minor);
        if (minor < 0)
        {
            return new HandshakeResult(false, default);
        }

        return new HandshakeResult(true, new HawVersion(local.Major, minor));
    }
}

public enum HandshakePhase
{
    Disconnected,
    AwaitingHello,
    AwaitingAck,
    AwaitingReady,
    Ready,
    Rejected
}

public sealed class HawHandshakeSession
{
    private readonly HawVersion local;
    private readonly bool isHost;

    public HawHandshakeSession(HawVersion local, bool isHost)
    {
        this.local = local;
        this.isHost = isHost;
    }

    public HandshakePhase Phase { get; private set; } = HandshakePhase.Disconnected;

    public HawVersion? NegotiatedVersion { get; private set; }

    public string? Round { get; private set; }

    public string? RemoteSender { get; private set; }

    internal void Reset()
    {
        Phase = HandshakePhase.Disconnected;
        NegotiatedVersion = null;
        Round = null;
        RemoteSender = null;
    }

    public HandshakeHello Begin(string sender)
    {
        if (isHost)
        {
            throw new InvalidOperationException("The host waits for HELLO.");
        }

        if (string.IsNullOrWhiteSpace(sender))
        {
            throw new ArgumentException("Sender is required.", nameof(sender));
        }

        Phase = HandshakePhase.AwaitingAck;
        return new HandshakeHello(new[] { local.Major }, new[] { local.Minor }, sender);
    }

    public HandshakeAck ReceiveHello(HandshakeHello hello, string round, string sender)
    {
        if (!isHost)
        {
            throw new InvalidOperationException("Only the host accepts HELLO.");
        }

        if (hello.Majors is null || hello.Minors is null || hello.Majors.Count == 0 || hello.Minors.Count == 0)
        {
            Phase = HandshakePhase.Rejected;
            return new HandshakeAck(false, local.Major, 0, round ?? string.Empty, sender ?? string.Empty);
        }

        if (!hello.Majors.Contains(local.Major))
        {
            Phase = HandshakePhase.Rejected;
            return new HandshakeAck(false, local.Major, 0, round ?? string.Empty, sender ?? string.Empty);
        }

        var negotiated = HawHandshake.Negotiate(local, new HawVersion(local.Major, hello.Minors.Max()));
        if (!negotiated.Accepted)
        {
            Phase = HandshakePhase.Rejected;
            return new HandshakeAck(false, local.Major, 0, round ?? string.Empty, sender ?? string.Empty);
        }

        Phase = HandshakePhase.AwaitingReady;
        Round = round;
        RemoteSender = hello.Sender;
        NegotiatedVersion = negotiated.Version;
        return new HandshakeAck(true, negotiated.Version.Major, negotiated.Version.Minor, round, sender);
    }

    public bool ReceiveAck(HandshakeAck ack, string localSender, out HandshakeReady ready)
    {
        ready = default;
        if (isHost)
        {
            throw new InvalidOperationException("Only the initiator accepts HELLO_ACK.");
        }

        if (Phase != HandshakePhase.AwaitingAck || !ack.Accepted || ack.Major != local.Major || ack.Minor < 0 || ack.Minor > local.Minor)
        {
            Phase = HandshakePhase.Rejected;
            return false;
        }

        NegotiatedVersion = new HawVersion(ack.Major, ack.Minor);
        Round = ack.Round;
        RemoteSender = ack.Sender;
        ready = new HandshakeReady(ack.Round, localSender);
        Phase = HandshakePhase.Ready;
        return true;
    }

    public bool ReceiveReady(HandshakeReady ready)
    {
        if (!isHost)
        {
            throw new InvalidOperationException("Only the host accepts READY.");
        }

        if (Phase != HandshakePhase.AwaitingReady)
        {
            Phase = HandshakePhase.Rejected;
            return false;
        }

        if (!string.Equals(ready.Round, Round, StringComparison.Ordinal) || string.IsNullOrWhiteSpace(ready.Sender))
        {
            Phase = HandshakePhase.Rejected;
            return false;
        }

        if (!string.IsNullOrEmpty(RemoteSender) && !string.Equals(ready.Sender, RemoteSender, StringComparison.Ordinal))
        {
            Phase = HandshakePhase.Rejected;
            return false;
        }

        Phase = HandshakePhase.Ready;
        return true;
    }
}
