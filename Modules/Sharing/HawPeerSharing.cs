using System;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;

namespace HawCore;

// Generic peer-sharing primitives lifted out of ItemMarkerProMax's session-mark network layer. They know nothing
// about marks, markers or icons: a consumer picks its own capability namespace and wire format and keeps its own
// domain logic, while the capability text format, the publish ledger, the recipient-nonce/sequence gate and the
// bounded per-peer retry policy live here once for every consumer.

/// <summary>
/// What a machine publishes about itself so its teammates know it speaks one shared feature. The value names the
/// feature's own namespace and version, the publishing machine's id and the random value this machine wants echoed
/// back by anyone that sends it data. A peer that does not publish this exact namespace is never addressed.
/// </summary>
public static class HawCapability
{
    /// <summary>The exact shape a peer has to publish: <c>&lt;namespace&gt;:&lt;sender&gt;:&lt;nonce&gt;</c>, both in lower-case hex.</summary>
    public static string Format(string capabilityNamespace, ulong sender, ulong nonce)
        => capabilityNamespace + ":" + sender.ToString("x16") + ":" + nonce.ToString("x16");

    /// <summary>
    /// Reads a published capability. The id inside the value has to be the member that published it, so one member
    /// cannot stand in for another by copying its text; a malformed or foreign value is simply "no capability".
    /// </summary>
    public static bool TryParse(string capabilityNamespace, string text, ulong expectedSender, out ulong sender, out ulong nonce)
    {
        sender = 0UL;
        nonce = 0UL;
        if (string.IsNullOrEmpty(capabilityNamespace) || string.IsNullOrEmpty(text))
            return false;

        string[] parts = text.Split(':');
        if (parts.Length != 3)
            return false;

        if (!string.Equals(parts[0], capabilityNamespace, StringComparison.Ordinal))
            return false;

        if (!ulong.TryParse(parts[1], NumberStyles.HexNumber, null, out sender))
            return false;

        if (!ulong.TryParse(parts[2], NumberStyles.HexNumber, null, out nonce))
            return false;

        if (sender == 0UL || nonce == 0UL)
            return false;

        return expectedSender == 0UL || sender == expectedSender;
    }
}

/// <summary>
/// What this machine last put into a lobby, kept so a drain can answer "is the published value still the current
/// one" with integer comparisons instead of building the value again. Comparing the (lobby, account, nonce) triple is
/// allocation free; formatting it is not. The record is invalidated <em>before</em> a value is taken back from the
/// lobby it names, so a transport failure can never leave the cache claiming a value this machine no longer stands
/// behind.
/// </summary>
public sealed class HawPublishLedger
{
    private readonly string capabilityNamespace;
    private ulong _lobby;
    private ulong _self;
    private ulong _nonce;

    public HawPublishLedger(string capabilityNamespace)
    {
        this.capabilityNamespace = capabilityNamespace ?? throw new ArgumentNullException(nameof(capabilityNamespace));
    }

    /// <summary>True while a value this machine wrote is still the one it stands behind.</summary>
    public bool HasValue => _lobby != 0UL && _self != 0UL && _nonce != 0UL;

    /// <summary>The lobby the remembered value was written into; 0 when there is none.</summary>
    public ulong Lobby => _lobby;

    /// <summary>Whether (lobby, account, random value) is exactly what was last written. No allocation, no formatting.</summary>
    public bool IsCurrent(ulong lobby, ulong self, ulong nonce)
        => _nonce != 0UL && lobby == _lobby && self == _self && nonce == _nonce;

    /// <summary>The value to write, built here and nowhere else. Null when the triple is not publishable.</summary>
    public string? Describe(ulong lobby, ulong self, ulong nonce)
    {
        if (lobby == 0UL || self == 0UL || nonce == 0UL)
            return null;

        return HawCapability.Format(capabilityNamespace, self, nonce);
    }

    /// <summary>Records that the value was accepted by the lobby.</summary>
    public void Commit(ulong lobby, ulong self, ulong nonce)
    {
        _lobby = lobby;
        _self = self;
        _nonce = nonce;
    }

    /// <summary>Forgets the value and hands back the lobby it named, so a withdrawal can still address that lobby.</summary>
    public ulong Invalidate()
    {
        ulong lobby = _lobby;
        _lobby = 0UL;
        _self = 0UL;
        _nonce = 0UL;
        return lobby;
    }
}

/// <summary>
/// The gate every received datagram passes before it can touch anything: the packet has to echo the random value
/// <em>this</em> machine published at the moment the sender ran its command, and a sender's sequence has to move
/// forward, so a duplicated or reordered packet adds nothing. Rotating the value drops every sequence table with it.
/// The sequence is only committed once the whole payload is here (a payload may be split across datagrams).
/// </summary>
public sealed class HawPeerWireGate
{
    private readonly Dictionary<ulong, uint> _lastSequence = new();

    /// <summary>The value this machine currently expects to be echoed; 0 means "not publishable yet, accept nothing".</summary>
    public ulong LocalNonce { get; private set; }

    public int TrackedSenders => _lastSequence.Count;

    /// <summary>Takes a fresh random value and forgets every sequence seen under the previous one.</summary>
    public ulong Rotate()
    {
        ulong nonce;
        do
        {
            nonce = BitConverter.ToUInt64(RandomNumberGenerator.GetBytes(8), 0);
        }
        while (nonce == 0UL);

        Rotate(nonce);
        return nonce;
    }

    /// <summary>Rotates to an explicit value (used by the regression suite and to restore a known-good value).</summary>
    public void Rotate(ulong nonce)
    {
        LocalNonce = nonce;
        _lastSequence.Clear();
    }

    /// <summary>
    /// True when a datagram of this (sender, nonce, sequence) may still be read: the sender has to be a real other
    /// machine, the nonce has to be the one this machine holds right now, and the sequence may not be older than the
    /// newest complete payload already applied from that sender. It deliberately does not record anything.
    /// </summary>
    public bool Allows(ulong sender, ulong nonce, uint sequence, ulong localId)
    {
        if (sender == 0UL || sender == localId)
            return false;

        if (LocalNonce == 0UL || nonce != LocalNonce)
            return false;

        if (sequence == 0U)
            return false;

        return !_lastSequence.TryGetValue(sender, out uint last) || sequence > last;
    }

    /// <summary>Records that this sender's payload was applied, so a duplicate or an older one is refused from now on.</summary>
    public void Commit(ulong sender, uint sequence)
    {
        if (sender == 0UL || sequence == 0U)
            return;

        _lastSequence[sender] = sequence;
    }
}

/// <summary>
/// The bounded retry of a directed send. A dedicated Steam channel only becomes routable once the other side has
/// accepted the session, so a refusal says "not yet", not "never". After a refusal the peer is skipped for a growing,
/// capped number of commands and then tried again, at most <see cref="MaxAttemptsPerValue"/> times per random value,
/// and its budget is restored as soon as the peer publishes a new value of its own. Nothing is ever re-sent: a retry
/// addresses the <em>current</em> command's payload.
/// </summary>
public sealed class HawPeerRetryTable
{
    /// <summary>Hard cap on send attempts per peer and random value.</summary>
    public const int MaxAttemptsPerValue = 6;

    private static readonly int[] SkipCommands = { 2, 4, 8, 16 };

    private sealed class Entry
    {
        internal int Attempts;
        internal int AttemptedAtCommand;
        internal ulong PeerNonce;
    }

    private readonly Dictionary<ulong, Entry> _entries = new();
    private int _command;

    public int Count => _entries.Count;

    public void Clear() => _entries.Clear();

    public void BeginCommand() => _command++;

    /// <summary>Notes the value this peer currently publishes; a republished value restores its budget.</summary>
    public void ObservePeer(ulong peerId, ulong peerNonce)
    {
        if (peerId == 0UL || peerNonce == 0UL)
            return;

        if (!_entries.TryGetValue(peerId, out Entry? entry))
            return;

        if (entry.PeerNonce != 0UL && entry.PeerNonce != peerNonce)
        {
            _entries.Remove(peerId);
            return;
        }

        entry.PeerNonce = peerNonce;
    }

    public bool ShouldAttempt(ulong peerId)
    {
        if (peerId == 0UL)
            return false;

        if (!_entries.TryGetValue(peerId, out Entry? entry))
            return true;

        if (entry.Attempts >= MaxAttemptsPerValue)
            return false;

        int skip = SkipCommands[Math.Min(entry.Attempts, SkipCommands.Length) - 1];
        return _command >= entry.AttemptedAtCommand + skip;
    }

    public void NoteRefused(ulong peerId, ulong peerNonce)
    {
        if (peerId == 0UL)
            return;

        if (!_entries.TryGetValue(peerId, out Entry? entry))
        {
            entry = new Entry();
            _entries[peerId] = entry;
        }

        entry.Attempts++;
        entry.AttemptedAtCommand = _command;
        if (peerNonce != 0UL)
            entry.PeerNonce = peerNonce;
    }

    public void NoteAccepted(ulong peerId)
    {
        if (peerId != 0UL)
            _entries.Remove(peerId);
    }
}

/// <summary>The one transport operation a directed protocol needs, implemented by the Steam channel and by test doubles.</summary>
public interface IHawPeerLink
{
    /// <summary>Hands one datagram to one peer. False when the transport refused it (no session, peer gone).</summary>
    bool Send(ulong peerId, byte[] payload);

    /// <summary>Reads at most one queued datagram; false when nothing is queued.</summary>
    bool TryReceive(out ulong senderId, out byte[] payload);
}
