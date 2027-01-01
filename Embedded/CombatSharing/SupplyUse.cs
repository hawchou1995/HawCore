using System;
using System.Collections.Generic;

namespace HawChow.GTFOCombatPanel;

// Which resource pack a use was (1.19.34). The settlement row prints the three kinds separately, and a use is
// exactly one of them: an ammo pack is Standard/Special, a tool pack refilled the class channel, and a medical
// pack is the giver-sourced `ReceiveAddHealth`. Nothing else counts as a pack.
public enum SupplyPackKind
{
    Ammo = 0,
    Tool = 1,
    Medical = 2,
}

// 1.19.38: which half of a use this machine could not read. The recorded expedition printed one sentence -
// "ammo supply use was not measured completely" - for three different failures (the before-read threw, the
// after-read threw, the change never arrived), and a reader could not tell an unreadable page from a packet
// this machine never saw. The flags below are what `AddChange` really compared; the log prints them.
[Flags]
public enum SupplyUseGap
{
    None = 0,
    Before = 1,
    After = 2,
    Intended = 4,
    Applied = 8,
}

// A resource-pack use can fill more than one weapon. Combine its native ammo-unit changes first,
// then count exactly one utilization ratio. Different uses are averaged by ImpactCounters.
public sealed class SupplyUse
{
    public double Intended { get; private set; }
    public double Effective { get; private set; }
    public int Changes { get; private set; }
    private SupplyUseGap _gap;
    private bool _recorded;
    private bool _consumptionRecorded;


    public bool RecordConsumption(ImpactCounters receiver, SupplyPackKind kind)
    {
        if (_consumptionRecorded || receiver == null || Invalid || Changes == 0 ||
            !double.IsFinite(Intended) || !double.IsFinite(Effective) || Intended <= 0 || Effective <= 0) return false;
        receiver.CreditSelfSupply(kind);
        _consumptionRecorded = true;
        return true;
    }
    // 1.19.35 (review fix): the released one-bit overload (`true` = ammo pack, `false` = "not an ammo pack") is gone.
    // `false` was read as a *tool* pack, but the medical path used it too - one bit cannot answer a row with three
    // kinds, and a medical pack passed through it was counted as a tool pack. Every caller names its kind now, so the
    // compiler keeps a pack of an unnamed kind out of this method instead of a comment doing it.

    // 1.19.35: the same one-pack-once accounting for a use whose *kind* this machine cannot name - a heal whose native
    // `pAddHealthData.source` did not resolve to a player agent at all. The pack really was consumed, so the row's total
    // keeps it; the split is what cannot be claimed, and calling that pack a 血包 was the fabrication this exists to stop. The
    // validity rule is `RecordConsumption`'s own, so a use nobody gained anything from still counts nothing at all.
    // 1.19.39: "did not resolve to a player" is the whole test. A player this machine merely does not *track* is not this
    // case - see `RecordHealthConsumption`, which is what the heal path calls now.
    public bool RecordConsumptionUnknown(ImpactCounters receiver)
    {
        if (_consumptionRecorded || receiver == null || Invalid || Changes == 0 ||
            !double.IsFinite(Intended) || !double.IsFinite(Effective) || Intended <= 0 || Effective <= 0) return false;
        receiver.CreditSelfSupplyUnknown();
        _consumptionRecorded = true;
        return true;
    }

    // 1.19.39: a giver-sourced heal answers two questions and the packet settles only one of them. What the heal *was*
    // comes from `pAddHealthData.source`: it resolved to a player agent, so a player gave a health pack. Whose row this
    // machine keeps is a different fact - a client keeps its own row and the host publishes the rest - and it used to
    // decide the kind as well: `SupplyTracker` asked its tracking rule about the giver, so the same heal was one 血包 on
    // the host and a pack of no name on a client. The kind is read off the packet here; ownership still decides only
    // where the *efficiency* is credited, which is the tracking test in `SupplyTracker.Record`.
    public bool RecordHealthConsumption(ImpactCounters receiver, bool sourceResolvedToPlayer)
        => sourceResolvedToPlayer
            ? RecordConsumption(receiver, SupplyPackKind.Medical)
            : RecordConsumptionUnknown(receiver);

    public bool Invalid { get; private set; }

    // The gap this use cannot close, named field by field. `Applied` is the case with no unreadable number
    // at all: the scope ended without a single applied change reaching it, so there is no after-read to
    // blame and nothing to average - which is a different fact from `After` (a read that ran and failed).
    public SupplyUseGap Unmeasured => _gap == SupplyUseGap.None && Changes == 0 ? SupplyUseGap.Applied : _gap;

    // The same gap as the words the diagnostic line prints, in a fixed order so two logs compare.
    public string UnmeasuredFields => Describe(Unmeasured);

    public static string Describe(SupplyUseGap gap)
    {
        if (gap == SupplyUseGap.None) return "none";
        var parts = new List<string>(4);
        if ((gap & SupplyUseGap.Before) != 0) parts.Add("before");
        if ((gap & SupplyUseGap.After) != 0) parts.Add("after");
        if ((gap & SupplyUseGap.Intended) != 0) parts.Add("intended");
        if ((gap & SupplyUseGap.Applied) != 0) parts.Add("applied");
        return string.Join("+", parts);
    }

    public void AddChange(double before, double after, double intended)
    {
        bool beforeRead = double.IsFinite(before) && before >= 0;
        bool intendedRead = double.IsFinite(intended) && intended > 0;
        // The after side is only blamed when there was a before reading to compare it with: an unreadable
        // before already explains why no difference exists, and naming both would send a reader looking for a
        // second failure that never happened.
        bool afterRead = double.IsFinite(after) && after >= before - 0.0001;
        if (!beforeRead) _gap |= SupplyUseGap.Before;
        else if (!afterRead) _gap |= SupplyUseGap.After;
        if (!intendedRead) _gap |= SupplyUseGap.Intended;
        if (!beforeRead || !afterRead || !intendedRead)
        {
            Invalid = true;
            return;
        }
        Intended += intended;
        Effective += Math.Min(intended, Math.Max(0, after - before));
        Changes++;
    }

    public bool Record(ImpactCounters counters)
    {
        if (_recorded || counters == null || Invalid || Changes == 0 || !double.IsFinite(Intended) || !double.IsFinite(Effective)) return false;
        counters.RecordSupply(Effective, Intended);
        _recorded = true;
        return true;
    }
}

// Where a pickup's giver identity came from. `Scope` is a nested native callback that named the giver
// itself, `Give` is the pack use this machine remembered (the only source a client has), and `Sender` is
// the delivery's sender, which only the authority machine may read.
public enum SupplyGiverSource
{
    None = 0,
    Scope = 1,
    Give = 2,
    Sender = 3,
}

// The sender of a replicated delivery, as one machine can read it: who it was, and whether that machine
// may treat it as the giver.
public struct SupplySenderCandidate
{
    public ulong Lookup;
    public bool Allowed;
}

// `pAmmoGive` carries the receiver and the three shares and nothing else, and the authority relays it
// (`SNet_AuthorativeAction.Ask` on the pack user's machine, `Do` on the master, which broadcasts the
// settled copy). The sender of the copy a client receives is therefore the master that forwarded it, and
// the sender of the copy the master applies to its own action is whatever packet it handled last. A
// sender is only ever a giver on the authority machine, only when it is another player, and only when
// that player is in a slot - never the local player, which is exactly what a forwarded copy looks like.
public static class SupplyGiverRule
{
    public static bool SenderAllowed(bool isMaster, bool senderIsLocal, bool senderInSlot)
        => isMaster && !senderIsLocal && senderInSlot;
}

// The local ammo/tool capture contract of `SupplyPatches`: the send and receive hooks each need
// their prefix and their finalizer, and the native pickup hook needs its prefix and its postfix.
// A prefix alone opens a scope that is never closed (or a before-read never paired), so the
// all-zero supply split can only be confirmed when every one of these six slots is registered.
[Flags]
public enum SupplyPatchSlot
{
    None = 0,
    SenderPrefix = 1,
    SenderFinalizer = 2,
    ReceiverPrefix = 4,
    ReceiverFinalizer = 8,
    PickupPrefix = 16,
    PickupPostfix = 32,
}

public static class SupplyPatchEvidence
{
    public const SupplyPatchSlot Required =
        SupplyPatchSlot.SenderPrefix | SupplyPatchSlot.SenderFinalizer
        | SupplyPatchSlot.ReceiverPrefix | SupplyPatchSlot.ReceiverFinalizer
        | SupplyPatchSlot.PickupPrefix | SupplyPatchSlot.PickupPostfix;

    // The host's own ReceiveAmmoGive->PickupAmmo delivery path (the two native callbacks, prefix+finalizer for
    // the packet and prefix+postfix for the pickup) is a separate contract from the old six-slot local proof.
    public const SupplyPatchSlot HostDelivery =
        SupplyPatchSlot.ReceiverPrefix | SupplyPatchSlot.ReceiverFinalizer
        | SupplyPatchSlot.PickupPrefix | SupplyPatchSlot.PickupPostfix;

    public static bool Complete(SupplyPatchSlot installed, bool captureGap)
        => !captureGap && (installed & Required) == Required;

    public static bool HostDeliveryComplete(SupplyPatchSlot installed)
        => (installed & HostDelivery) == HostDelivery;
}

// Per-run proof for the all-zero supply split. It is verified once at the run's own edge (never
// on a frame), so missing hooks stay a refusal for the whole run even if a later reading were
// complete; a capture gap observed anywhere in the run is sticky too. Only Reset clears it, and
// an unverified proof is incomplete (fail closed).
public sealed class SupplyCaptureProof
{
    private bool _verified, _hooksComplete, _gap;

    public void Reset() { _verified = false; _hooksComplete = false; _gap = false; }

    public void Verify(SupplyPatchSlot installed)
    {
        if (_verified) return;
        _verified = true;
        _hooksComplete = SupplyPatchEvidence.Complete(installed, false);
    }

    public void NoteCaptureGap() { _gap = true; }

    public bool Verified => _verified;
    public bool HooksComplete => _verified && _hooksComplete;
    public bool Complete => _verified && _hooksComplete && !_gap;
}

// The ammo give as the machine that opened the pack knows it. The pickup that moves the numbers is
// applied from the replicated packet on the machines that own the receivers, so the pair has to be
// remembered here rather than read from the delivery: one record per native give, claimed once, and
// retired by age so a delivery that never arrives leaves nothing behind. Records are matched on the
// receiver and on the three shares, which is what tells one pack use from another in the same frame.
public sealed class SupplyGiveLedger
{
    public const double MaxAgeSeconds = 1.5;
    public const double ShareTolerance = 0.0001;
    public const int Capacity = 32;

    private struct Give
    {
        public ulong Giver;
        public ulong Receiver;
        public double Standard, Special, Tool;
        public double ExpiresAt;
    }

    private readonly List<Give> _pending = new List<Give>();

    public int Count { get { return _pending.Count; } }

    // One native give. Unusable shares are refused instead of stored as a guess: a record that can never
    // match does not credit anybody, and a zero share means the pack did not touch that channel.
    public bool Register(ulong giver, ulong receiver, double standard, double special, double tool, double now)
    {
        if (giver == 0UL || receiver == 0UL || !double.IsFinite(now)) return false;
        if (!Usable(standard) || !Usable(special) || !Usable(tool)) return false;
        if (!(standard > 0) && !(special > 0) && !(tool > 0)) return false;
        Prune(now);
        while (_pending.Count >= Capacity) _pending.RemoveAt(0);
        _pending.Add(new Give
        {
            Giver = giver,
            Receiver = receiver,
            Standard = standard,
            Special = special,
            Tool = tool,
            ExpiresAt = now + MaxAgeSeconds,
        });
        return true;
    }

    // Name the giver of one delivered give. A nested scope that already named the giver wins and retires
    // the remembered copy (so a later packet cannot reuse it), then the oldest remembered give for the
    // same receiver and shares is claimed, then - authority machine only - the sender. Nothing is
    // resolved from a guess: the answer is `false` with `None` when this machine cannot name the giver.
    public bool TryResolve(ulong receiver, double standard, double special, double tool, double now,
        ulong scopedGiver, SupplySenderCandidate sender, out ulong giver, out SupplyGiverSource source)
    {
        giver = 0UL;
        source = SupplyGiverSource.None;
        if (receiver == 0UL || !double.IsFinite(now)) return false;
        Prune(now);
        if (scopedGiver != 0UL)
        {
            for (int i = 0; i < _pending.Count; i++)
            {
                if (_pending[i].Giver != scopedGiver || _pending[i].Receiver != receiver) continue;
                if (!Matches(_pending[i], standard, special, tool)) continue;
                _pending.RemoveAt(i);
                break;
            }
            giver = scopedGiver;
            source = SupplyGiverSource.Scope;
            return true;
        }
        for (int i = 0; i < _pending.Count; i++)
        {
            if (_pending[i].Receiver != receiver || !Matches(_pending[i], standard, special, tool)) continue;
            giver = _pending[i].Giver;
            source = SupplyGiverSource.Give;
            _pending.RemoveAt(i);
            return true;
        }
        if (sender.Allowed && sender.Lookup != 0UL)
        {
            giver = sender.Lookup;
            source = SupplyGiverSource.Sender;
            return true;
        }
        return false;
    }

    public void Clear() { _pending.Clear(); }

    private static bool Usable(double share) { return double.IsFinite(share) && share >= 0; }

    private static bool Matches(Give give, double standard, double special, double tool)
        => Near(give.Standard, standard) && Near(give.Special, special) && Near(give.Tool, tool);

    private static bool Near(double remembered, double delivered)
        => double.IsFinite(delivered) && Math.Abs(remembered - delivered) <= ShareTolerance;

    private void Prune(double now)
    {
        for (int i = _pending.Count - 1; i >= 0; i--)
            if (now > _pending[i].ExpiresAt) _pending.RemoveAt(i);
    }
}

// 1.19.20 network supply evidence bits, shared by `SupplyTracker.LocalSupplyMask` and the network integration.
public static class LocalSupplyBits
{
    public const byte Ammo = 1;
    public const byte Tool = 2;
    public const byte Medical = 4;
}

// Per-receiver, per-kind local ammo/tool completeness. The six-slot hook proof stays `SupplyCaptureProof` unchanged;
// this ledger only decides whether the local observation of one beneficiary's ammo or tool stream is complete for
// this run. A client can vouch for itself; the host for itself and the bots it simulates. Nothing is assumed after a
// real capture gap, a mid-join, a roster gap, a role change or a reset.
public sealed class LocalSupplyLedger
{
    private bool _active, _anchored, _masterAtStart, _roleChanged, _lastMaster, _frozen, _frozenMaster;
    private bool _inLevelSeen, _startRosterKnown, _rosterGap, _globalGap;
    private readonly HashSet<ulong> _startRoster = new HashSet<ulong>();
    private readonly HashSet<ulong> _left = new HashSet<ulong>();
    private readonly Dictionary<ulong, byte> _gaps = new Dictionary<ulong, byte>();

    public void Reset()
    {
        _active = _anchored = _masterAtStart = _roleChanged = _lastMaster = _frozen = _frozenMaster = false;
        _inLevelSeen = _startRosterKnown = _rosterGap = _globalGap = false;
        _startRoster.Clear(); _left.Clear(); _gaps.Clear();
    }

    public void Begin(bool isMaster, bool fromGenerating)
    {
        Reset();
        _active = true;
        _anchored = fromGenerating;
        _masterAtStart = _lastMaster = isMaster;
    }

    public void NoteFrame(bool isMaster)
    {
        if (!_active || _frozen) return;
        _lastMaster = isMaster;
        if (isMaster != _masterAtStart) _roleChanged = true;
    }

    // Called once per in-level frame. The first call is the start roster: a beneficiary absent from it (mid-join)
    // never becomes complete later. A later unreadable/unknown roster or an empty roster is a gap; a start member
    // missing from a later readable roster has left and is withdrawn for the rest of the run.
    public void NoteRoster(bool readable, bool unknownSeat, IReadOnlyList<ulong> lookups)
    {
        if (!_active || _frozen) return;
        bool usable = readable && !unknownSeat && lookups != null && lookups.Count > 0 && !ContainsZero(lookups);
        if (!_inLevelSeen)
        {
            _inLevelSeen = true;
            if (!usable) { _rosterGap = true; return; }
            _startRosterKnown = true;
            for (int i = 0; i < lookups.Count; i++) _startRoster.Add(lookups[i]);
            return;
        }
        if (!usable) { _rosterGap = true; return; }
        foreach (ulong start in _startRoster)
            if (!Contains(lookups, start)) _left.Add(start);
    }

    public void NoteGap(ulong receiver, bool ammo, bool tool)
    {
        if (!_active || _frozen) return;
        byte bits = (byte)((ammo ? LocalSupplyBits.Ammo : 0) | (tool ? LocalSupplyBits.Tool : 0));
        if (bits == 0) bits = (byte)(LocalSupplyBits.Ammo | LocalSupplyBits.Tool);
        if (receiver == 0UL) { _globalGap = true; return; }
        _gaps.TryGetValue(receiver, out byte old);
        _gaps[receiver] = (byte)(old | bits);
    }

    public void NoteGlobalGap()
    {
        if (_active && !_frozen) _globalGap = true;
    }

    public void Freeze()
    {
        if (!_active || _frozen) return;
        _frozen = true;
        _frozenMaster = _lastMaster;
    }

    // `hooksComplete` is `SupplyCaptureProof.HooksComplete` (verified once at the run edge; all six slots present).
    // A receiver-specific gap only withdraws its own bits; a tool-only gap leaves Ammo valid and vice versa.
    public byte Mask(ulong receiver, bool isLocal, bool isBot, bool inSlot, bool isMasterNow, bool hooksComplete)
    {
        if (!_active || !_anchored || _roleChanged || _globalGap || !_startRosterKnown || _rosterGap || !hooksComplete) return 0;
        if (receiver == 0UL || !inSlot) return 0;
        bool master = _frozen ? _frozenMaster : isMasterNow;
        if (master != _masterAtStart) return 0;
        if (!_startRoster.Contains(receiver) || _left.Contains(receiver)) return 0;
        if (!isLocal && !(isBot && master && _masterAtStart)) return 0;
        _gaps.TryGetValue(receiver, out byte gap);
        return (byte)((LocalSupplyBits.Ammo | LocalSupplyBits.Tool) & ~gap);
    }

    private static bool ContainsZero(IReadOnlyList<ulong> values)
    {
        for (int i = 0; i < values.Count; i++) if (values[i] == 0UL) return true;
        return false;
    }

    private static bool Contains(IReadOnlyList<ulong> values, ulong lookup)
    {
        for (int i = 0; i < values.Count; i++) if (values[i] == lookup) return true;
        return false;
    }
}

// Who actually performed a local pack application, verified against the player object (never a guess).
public enum LocalApplicationRole
{
    Invalid = 0,
    LocalPlayer = 1,
    SimulatedBot = 2,
    Remote = 3,
}

// The local application-source medical contribution per beneficiary. Only `PackApplyResult.Applied` with a
// verified local-player or host-simulated-bot owner is counted, each beneficiary once per application and each
// PackId once; heals, doses and received network receipts are never inputs here. Completeness does not require
// being host and is not refused by other humans in the lobby; role loss, an unanchored run, missing application
// hooks or any unattributed/invalid record withdraw the affected receivers (or everyone when unattributed).
public sealed class LocalMedicalLedger
{
    private bool _active, _anchored, _masterAtStart, _roleChanged, _lastMaster, _frozen, _frozenMaster, _globalGap;
    private readonly HashSet<long> _applied = new HashSet<long>();
    private readonly Dictionary<ulong, long> _counts = new Dictionary<ulong, long>();
    private readonly HashSet<ulong> _unknown = new HashSet<ulong>();

    public void Reset()
    {
        _active = _anchored = _masterAtStart = _roleChanged = _lastMaster = _frozen = _frozenMaster = _globalGap = false;
        _applied.Clear(); _counts.Clear(); _unknown.Clear();
    }

    public void Begin(bool isMaster, bool fromGenerating)
    {
        Reset();
        _active = true;
        _anchored = fromGenerating;
        _masterAtStart = _lastMaster = isMaster;
    }

    public void NoteFrame(bool isMaster)
    {
        if (!_active || _frozen) return;
        _lastMaster = isMaster;
        if (isMaster != _masterAtStart) _roleChanged = true;
    }

    public void Freeze()
    {
        if (!_active || _frozen) return;
        _frozen = true;
        _frozenMaster = _lastMaster;
    }

    public void NoteGap(ulong receiver)
    {
        if (!_active || _frozen) return;
        if (receiver == 0UL) _globalGap = true; else _unknown.Add(receiver);
    }

    public void Record(PackApplyResult result, LocalApplicationRole role)
    {
        if (!_active || _frozen) return;
        if (result.Unobserved > 0 || result.Mismatches > 0) _globalGap = true;
        if (result.Outcome == PackApplyOutcome.Empty) return;
        if (result.Outcome != PackApplyOutcome.Applied) { Withdraw(result.Receivers); return; }
        bool verified = role == LocalApplicationRole.LocalPlayer
            || (role == LocalApplicationRole.SimulatedBot && _masterAtStart);
        if (!verified) { Withdraw(result.Receivers); return; }
        if (result.PackId != 0L && !_applied.Add(result.PackId)) return;
        IReadOnlyList<ulong> receivers = result.Receivers;
        if (receivers == null || receivers.Count == 0) { _globalGap = true; return; }
        var seen = new HashSet<ulong>();
        for (int i = 0; i < receivers.Count; i++)
        {
            ulong receiver = receivers[i];
            if (receiver == 0UL) { _globalGap = true; continue; }
            if (!seen.Add(receiver)) continue;
            _counts.TryGetValue(receiver, out long value);
            if (value < long.MaxValue) _counts[receiver] = value + 1;
        }
    }

    public long Contribution(ulong receiver)
    {
        if (receiver == 0UL) return 0;
        return _counts.TryGetValue(receiver, out long value) ? value : 0;
    }

    public bool Complete(ulong receiver, bool hooksComplete, bool isMasterNow)
    {
        if (!_active || !_anchored || _roleChanged || !hooksComplete || receiver == 0UL) return false;
        bool master = _frozen ? _frozenMaster : isMasterNow;
        if (master != _masterAtStart) return false;
        return !_globalGap && !_unknown.Contains(receiver);
    }

    private void Withdraw(IReadOnlyList<ulong> receivers)
    {
        if (receivers == null || receivers.Count == 0) { _globalGap = true; return; }
        bool any = false;
        for (int i = 0; i < receivers.Count; i++)
        {
            ulong receiver = receivers[i];
            if (receiver == 0UL) { _globalGap = true; continue; }
            _unknown.Add(receiver);
            any = true;
        }
        if (!any) _globalGap = true;
    }
}

// The host's independent "this beneficiary received no medical pack" negative proof. It is separate from the
// old single-player `MedicalCoverage.Complete`: a remote human in the roster does not negate it by itself.
// It holds only for a host that was host from a real run start, with a roster that never broke, medical entry
// hooks complete, the beneficiary present since the start roster, no locally known medical pack for them and no
// observed potential medical-pack heal landing on them (recorded before any early return in CaptureHealth, even
// when the giver could not be resolved). Any unattributed/invalid record withdraws everyone.
public sealed class HostMedicalNegative
{
    private bool _active, _anchored, _masterAtStart, _authorityLost, _lastMaster, _frozen, _frozenMaster;
    private bool _hooksComplete, _inLevelSeen, _startRosterKnown, _rosterGap, _globalGap;
    private readonly HashSet<ulong> _startRoster = new HashSet<ulong>();
    private readonly HashSet<ulong> _left = new HashSet<ulong>();
    private readonly HashSet<ulong> _treated = new HashSet<ulong>();

    public void Reset()
    {
        _active = _anchored = _masterAtStart = _authorityLost = _lastMaster = _frozen = _frozenMaster = false;
        _hooksComplete = _inLevelSeen = _startRosterKnown = _rosterGap = _globalGap = false;
        _startRoster.Clear(); _left.Clear(); _treated.Clear();
    }

    public void Begin(bool isMaster, bool fromGenerating)
    {
        Reset();
        _active = true;
        _anchored = fromGenerating;
        _masterAtStart = _lastMaster = isMaster;
    }

    public void NoteFrame(bool isMaster)
    {
        if (!_active || _frozen) return;
        _lastMaster = isMaster;
        if (!isMaster || isMaster != _masterAtStart) _authorityLost = true;
    }

    public void NoteHooks(bool complete)
    {
        if (!_active || _frozen) return;
        _hooksComplete = complete;
    }

    public void NoteRoster(bool readable, bool unknownSeat, IReadOnlyList<ulong> lookups)
    {
        if (!_active || _frozen) return;
        bool usable = readable && !unknownSeat && lookups != null && lookups.Count > 0 && !ContainsZero(lookups);
        if (!_inLevelSeen)
        {
            _inLevelSeen = true;
            if (!usable) { _rosterGap = true; return; }
            _startRosterKnown = true;
            for (int i = 0; i < lookups.Count; i++) _startRoster.Add(lookups[i]);
            return;
        }
        if (!usable) { _rosterGap = true; return; }
        foreach (ulong start in _startRoster)
            if (!Contains(lookups, start)) _left.Add(start);
    }

    // A potential medical-pack heal observed on a receiver (or unknown receiver -> everyone).
    public void ObservePotentialHeal(ulong receiver)
    {
        if (!_active || _frozen) return;
        if (receiver == 0UL) _globalGap = true; else _treated.Add(receiver);
    }

    public void NoteKnownMedical(ulong receiver)
    {
        if (!_active || _frozen) return;
        if (receiver == 0UL) _globalGap = true; else _treated.Add(receiver);
    }

    public void NoteUnattributed()
    {
        if (_active && !_frozen) _globalGap = true;
    }

    public void Freeze()
    {
        if (!_active || _frozen) return;
        _frozen = true;
        _frozenMaster = _lastMaster;
    }

    public bool CanConfirm(ulong receiver, bool receiverInSlot, bool isMasterNow)
    {
        if (!_active || !_anchored || !_masterAtStart || _authorityLost || !_hooksComplete) return false;
        if (_globalGap || _rosterGap || !_startRosterKnown || receiver == 0UL || !receiverInSlot) return false;
        bool master = _frozen ? _frozenMaster : isMasterNow;
        if (!master) return false;
        return _startRoster.Contains(receiver) && !_left.Contains(receiver) && !_treated.Contains(receiver);
    }

    private static bool ContainsZero(IReadOnlyList<ulong> values)
    {
        for (int i = 0; i < values.Count; i++) if (values[i] == 0UL) return true;
        return false;
    }

    private static bool Contains(IReadOnlyList<ulong> values, ulong lookup)
    {
        for (int i = 0; i < values.Count; i++) if (values[i] == lookup) return true;
        return false;
    }
}

// The host's own native delivery proof for a real remote human seat, independent of `LocalSupplyLedger` and
// its strict default. `PlayerBackpackManager.ReceiveAmmoGive` is the only native caller of the three
// `PlayerAmmoStorage.PickupAmmo` writes and applies them to the receiver's local or remote backpack; the host
// executes that authoritative pAmmoGive delivery. The route is proven either by the game's own registration at
// the run's start edge (`NoteBinding`: `m_giveAmmoPacket.m_incomingAction` bound to `ReceiveAmmoGive`) or by a real
// remote receiver callback that closed with all its positive shares matched to native pickups (`RouteObserved`).
// Never the mere absence of events or a corrupt/all-zero callback. Every observed delivery must close with its
// positive shares matched, the run must stay anchored/whole with its exact hook slots verified, and a
// receiver/kind gap withdraws only its bit. The old `LocalSupplyLedger.Mask` is untouched.
public sealed class HostAmmoDeliveryLedger
{
    private const int ChannelStandard = 0, ChannelSpecial = 1, ChannelClass = 2;
    private const int MaxOpenDeliveries = 32;

    private struct Delivery
    {
        public long Id;
        public ulong Receiver;
        public byte Expected, Observed;
        public bool Used, Remote, Failed;
    }

    private bool _active, _anchored, _masterAtStart, _roleChanged, _lastMaster, _frozen, _frozenMaster;
    private bool _inLevelSeen, _startRosterKnown, _rosterGap, _globalGap, _hooksComplete, _routeObserved;
    private bool _bindingChecked, _bindingVerified;
    private readonly HashSet<ulong> _startRoster = new HashSet<ulong>();
    private readonly HashSet<ulong> _left = new HashSet<ulong>();
    private readonly Dictionary<ulong, byte> _gaps = new Dictionary<ulong, byte>();
    private readonly Delivery[] _open = new Delivery[MaxOpenDeliveries];
    private long _nextId;

    public bool RouteObserved => _routeObserved;
    public bool BindingChecked => _bindingChecked;
    public bool BindingVerified => _bindingVerified;

    public void Reset()
    {
        _active = _anchored = _masterAtStart = _roleChanged = _lastMaster = _frozen = _frozenMaster = false;
        _inLevelSeen = _startRosterKnown = _rosterGap = _globalGap = _hooksComplete = _routeObserved = false;
        _bindingChecked = _bindingVerified = false;
        _startRoster.Clear(); _left.Clear(); _gaps.Clear();
        Array.Clear(_open, 0, _open.Length);
        _nextId = 0L;
    }

    public void Begin(bool isMaster, bool fromGenerating)
    {
        Reset();
        _active = true;
        _anchored = fromGenerating;
        _masterAtStart = _lastMaster = isMaster;
    }

    public void NoteFrame(bool isMaster)
    {
        if (!_active || _frozen) return;
        _lastMaster = isMaster;
        if (isMaster != _masterAtStart) _roleChanged = true;
    }

    public void NoteHooks(bool complete)
    {
        if (!_active || _frozen) return;
        _hooksComplete = complete;
    }

    // The game's own registration checked once at the run's start edge: the authoritative pAmmoGive action's
    // incoming handler is `ReceiveAmmoGive` (and its validation callback is `AmmoGiveValidation`). An unreadable
    // or wrong binding never proves the route, so a no-supply run cannot claim zero from silence.
    public void NoteBinding(bool verified)
    {
        if (!_active || _frozen) return;
        _bindingChecked = true;
        _bindingVerified = verified && _anchored && _masterAtStart;
    }

    public void NoteRoster(bool readable, bool unknownSeat, IReadOnlyList<ulong> lookups)
    {
        if (!_active || _frozen) return;
        bool usable = readable && !unknownSeat && lookups != null && lookups.Count > 0 && !ContainsZero(lookups);
        if (!_inLevelSeen)
        {
            _inLevelSeen = true;
            if (!usable) { _rosterGap = true; return; }
            _startRosterKnown = true;
            for (int i = 0; i < lookups.Count; i++) _startRoster.Add(lookups[i]);
            return;
        }
        if (!usable) { _rosterGap = true; return; }
        foreach (ulong start in _startRoster)
            if (!Contains(lookups, start)) _left.Add(start);
    }

    public long BeginDelivery(ulong receiver, double standard, double special, double tool,
        bool receiverLocal, bool receiverBot, bool receiverInSlot)
    {
        if (!_active || _frozen || !_masterAtStart || _roleChanged) return 0L;
        if (receiver == 0UL) { _globalGap = true; return 0L; }
        int slot = -1;
        for (int i = 0; i < _open.Length; i++)
            if (!_open[i].Used) { slot = i; break; }
        if (slot < 0) { _globalGap = true; return 0L; }
        bool remote = !receiverLocal && !receiverBot && receiverInSlot;
        bool readable = SharesReadable(standard) && SharesReadable(special) && SharesReadable(tool);
        byte expected = 0;
        if (readable)
        {
            if (standard > 0) expected |= 1 << ChannelStandard;
            if (special > 0) expected |= 1 << ChannelSpecial;
            if (tool > 0) expected |= 1 << ChannelClass;
        }
        else NoteGap(receiver, true, true);
        long id = ++_nextId;
        _open[slot] = new Delivery { Id = id, Receiver = receiver, Expected = expected, Used = true, Remote = remote, Failed = !readable };
        return id;
    }

    public bool NotePickup(long handle, int channel)
    {
        if (!_active || _frozen || handle == 0L || channel < ChannelStandard || channel > ChannelClass)
        {
            NoteUnscopedPickup(channel);
            return false;
        }
        for (int i = 0; i < _open.Length; i++)
        {
            if (!_open[i].Used || _open[i].Id != handle) continue;
            int bit = 1 << channel;
            if ((_open[i].Expected & bit) == 0)
            {
                _open[i].Failed = true;
                NoteGap(_open[i].Receiver, channel != ChannelClass, channel == ChannelClass);
                return false;
            }
            _open[i].Observed |= (byte)bit;
            return true;
        }
        NoteUnscopedPickup(channel);
        return false;
    }

    // A PickupAmmo observed outside any open ReceiveAmmoGive delivery: the packet patch missed or something
    // else wrote the storage. The receiver cannot be named, so the whole run's proof is withdrawn.
    public void NoteUnscopedPickup(int channel)
    {
        if (!_active || _frozen || !_masterAtStart || _roleChanged) return;
        _globalGap = true;
    }

    public void NoteStorageUnavailable(long handle)
    {
        if (!_active || _frozen) return;
        for (int i = 0; i < _open.Length; i++)
        {
            if (!_open[i].Used || _open[i].Id != handle) continue;
            _open[i].Failed = true;
            NoteGap(_open[i].Receiver, true, true);
            return;
        }
        _globalGap = true;
    }

    public void NoteUnattributedDelivery()
    {
        if (!_active || _frozen || !_masterAtStart || _roleChanged) return;
        _globalGap = true;
    }

    public void NoteGap(ulong receiver, bool ammo, bool tool)
    {
        if (!_active || _frozen) return;
        byte bits = (byte)((ammo ? LocalSupplyBits.Ammo : 0) | (tool ? LocalSupplyBits.Tool : 0));
        if (bits == 0) bits = (byte)(LocalSupplyBits.Ammo | LocalSupplyBits.Tool);
        if (receiver == 0UL) { _globalGap = true; return; }
        _gaps.TryGetValue(receiver, out byte old);
        _gaps[receiver] = (byte)(old | bits);
    }

    public void NoteGlobalGap()
    {
        if (_active && !_frozen) _globalGap = true;
    }

    public bool EndDelivery(long handle)
    {
        if (!_active || _frozen || handle == 0L) return false;
        for (int i = 0; i < _open.Length; i++)
        {
            if (!_open[i].Used || _open[i].Id != handle) continue;
            Delivery delivery = _open[i];
            _open[i] = default;
            byte missed = (byte)(delivery.Expected & ~delivery.Observed);
            if ((missed & 0x3) != 0) NoteGap(delivery.Receiver, true, false);
            if ((missed & 0x4) != 0) NoteGap(delivery.Receiver, false, true);
            // Only a real positive remote callback that closed cleanly and matched every expected pickup proves
            // the route; an empty/all-zero, corrupt, mismatched or gapped callback never testifies for other seats.
            if (delivery.Remote && !delivery.Failed && delivery.Expected != 0 && delivery.Observed == delivery.Expected
                && !_gaps.ContainsKey(delivery.Receiver))
                _routeObserved = true;
            return true;
        }
        return false;
    }

    public void Freeze()
    {
        if (!_active || _frozen) return;
        _frozen = true;
        _frozenMaster = _lastMaster;
    }

    public byte Mask(ulong receiver, bool isLocal, bool isBot, bool inSlot, bool isMasterNow)
    {
        if (!_active || !_anchored || _roleChanged || _globalGap || !_startRosterKnown || _rosterGap || !_hooksComplete || !_masterAtStart) return 0;
        if (receiver == 0UL || !inSlot || isLocal || isBot) return 0;
        bool master = _frozen ? _frozenMaster : isMasterNow;
        if (!master || master != _masterAtStart) return 0;
        if (!_startRoster.Contains(receiver) || _left.Contains(receiver)) return 0;
        if ((!_bindingVerified && !_routeObserved) || HasOpen(receiver)) return 0;
        _gaps.TryGetValue(receiver, out byte gap);
        return (byte)((LocalSupplyBits.Ammo | LocalSupplyBits.Tool) & ~gap);
    }

    private bool HasOpen(ulong receiver)
    {
        for (int i = 0; i < _open.Length; i++)
            if (_open[i].Used && _open[i].Receiver == receiver) return true;
        return false;
    }

    private static bool SharesReadable(double share)
        => double.IsFinite(share) && share >= 0;

    private static bool ContainsZero(IReadOnlyList<ulong> values)
    {
        for (int i = 0; i < values.Count; i++) if (values[i] == 0UL) return true;
        return false;
    }

    private static bool Contains(IReadOnlyList<ulong> values, ulong lookup)
    {
        for (int i = 0; i < values.Count; i++) if (values[i] == lookup) return true;
        return false;
    }
}

// 1.19.102 / HawCore 1.3.30: the host's own native whole-run medical ledger, per beneficiary.
//
// `LocalMedicalLedger` counts only the applications THIS machine performed; `CoverageHolds` then needs every
// roster member to state its own Flags=2 whole-run coverage. A participant that runs no copy of this build, or
// whose own local ledger recorded a gap, therefore withdrew the beneficiary's medical confirmation on the host
// even when the host itself had observed every pack natively. This ledger closes that hole without asking any
// participant for a packet: on the host every medical pack application is observed natively, either as this
// machine's own bracketed application (deduction and give inside one `ApplyPack` bracket, identified by the
// bracket serial) or as another machine's spent health-pack charge paired with the single receiver it healed
// (`MedicalPackEvidence`, identified by the negative charge serial). Those two identity spaces never collide,
// so one application - A->B, B's self-use, A->B where B is the host - credits the beneficiary exactly once.
//
// It is ONE witness alongside the sender contributions, never added to them: `SupplyEvidenceLedger.Project`
// takes the maximum of the host-native whole-run total, the giver sum and the other witnesses, and only calls
// the figure exact while this ledger's whole-run coverage holds for that beneficiary and no witness is higher.
//
// Coverage is refused (fail closed) for a beneficiary on: no anchored run, host not master from the start,
// authority lost, missing hooks, roster unreadable/unknown/malformed or a member that left, a beneficiary
// outside the start roster, a charge paired with two candidate receivers (conflict), a giver-sourced heal
// nobody could pair (unmatched/refused/skipped) or any unattributed/unreadable record (global). Absence of
// events is never a proof until the run itself is whole.
public sealed class HostMedicalLedger
{
    public const int MaxApplications = 256;
    private const int MaxBeneficiaries = 8;

    private bool _active, _anchored, _masterAtStart, _authorityLost, _lastMaster, _frozen, _frozenMaster;
    private bool _hooksComplete, _inLevelSeen, _startRosterKnown, _rosterGap, _globalGap;
    private readonly HashSet<ulong> _startRoster = new HashSet<ulong>();
    private readonly HashSet<ulong> _left = new HashSet<ulong>();
    private readonly HashSet<long> _applications = new HashSet<long>();
    private readonly Dictionary<ulong, uint> _counts = new Dictionary<ulong, uint>();
    private readonly HashSet<ulong> _gap = new HashSet<ulong>();

    public int BeneficiaryCount => _counts.Count;
    public int ApplicationCount => _applications.Count;
    public bool GlobalGap => _globalGap;

    public void Reset()
    {
        _active = _anchored = _masterAtStart = _authorityLost = _lastMaster = _frozen = _frozenMaster = false;
        _hooksComplete = _inLevelSeen = _startRosterKnown = _rosterGap = _globalGap = false;
        _startRoster.Clear(); _left.Clear(); _applications.Clear(); _counts.Clear(); _gap.Clear();
    }

    public void Begin(bool isMaster, bool fromGenerating)
    {
        Reset();
        _active = true;
        _anchored = fromGenerating;
        _masterAtStart = _lastMaster = isMaster;
    }

    public void NoteFrame(bool isMaster)
    {
        if (!_active || _frozen) return;
        _lastMaster = isMaster;
        if (!isMaster || isMaster != _masterAtStart) _authorityLost = true;
    }

    public void NoteHooks(bool complete)
    {
        if (!_active || _frozen) return;
        _hooksComplete = complete;
    }

    public void NoteRoster(bool readable, bool unknownSeat, IReadOnlyList<ulong> lookups)
    {
        if (!_active || _frozen) return;
        bool usable = readable && !unknownSeat && lookups != null && lookups.Count > 0 && !ContainsZero(lookups);
        if (!_inLevelSeen)
        {
            _inLevelSeen = true;
            if (!usable) { _rosterGap = true; return; }
            _startRosterKnown = true;
            for (int i = 0; i < lookups.Count; i++) _startRoster.Add(lookups[i]);
            return;
        }
        if (!usable) { _rosterGap = true; return; }
        foreach (ulong start in _startRoster)
            if (!Contains(lookups, start)) _left.Add(start);
    }

    // One proven application: the bracket serial (positive) or the paired charge serial (negative), and each
    // distinct receiver it gave health to. The same id is never counted twice, so a replayed result adds nothing.
    public void NoteApplied(long applicationId, IReadOnlyList<ulong> receivers)
    {
        if (!_active || _frozen) return;
        if (receivers == null || receivers.Count == 0) { NoteGlobalGap(); return; }
        if (applicationId != 0L && !_applications.Add(applicationId)) return;
        if (applicationId == 0L || _applications.Count > MaxApplications) { _globalGap = true; return; }
        var seen = new HashSet<ulong>();
        for (int i = 0; i < receivers.Count; i++)
        {
            ulong receiver = receivers[i];
            if (receiver == 0UL) { _globalGap = true; continue; }
            if (!seen.Add(receiver)) continue;
            _counts.TryGetValue(receiver, out uint held);
            if (held < uint.MaxValue) _counts[receiver] = held + 1U;
        }
    }

    public void NoteUnmatched(ulong receiver) => NoteReceiverGap(receiver);

    // 1.3.30 fix (host-collection review P1): a confirmed health-pack charge was spent and no receiver could
    // be attributed to it (no heal inside the window). Whatever beneficiary it healed is unknown, so no
    // beneficiary's received-pack census can be called whole; the host-native proof is withdrawn for all.
    public void NoteUnpairedCharge()
    {
        if (_active && !_frozen) _globalGap = true;
    }

    public void NoteSkipped(ulong receiver) => NoteReceiverGap(receiver);

    public void NoteRefusedHeal(ulong receiver) => NoteReceiverGap(receiver);

    // A charge whose candidate set held more than one distinct receiver: the pack went to one of them and this
    // machine cannot say which, so each candidate's count can no longer be exact.
    public void NoteConflict(IReadOnlyList<ulong> candidates)
    {
        if (!_active || _frozen) return;
        if (candidates == null || candidates.Count == 0) { _globalGap = true; return; }
        for (int i = 0; i < candidates.Count; i++)
        {
            ulong receiver = candidates[i];
            if (receiver == 0UL) _globalGap = true; else _gap.Add(receiver);
        }
    }

    public void NoteGlobalGap()
    {
        if (_active && !_frozen) _globalGap = true;
    }

    // True when a determined uncertainty exists for this beneficiary (or the whole run): a two-candidate
    // charge, an unpaired charge, an unreadable remote pack, or a refused/unmatched giver-sourced heal.
    // HostNegative's independent zero proof may not re-confirm a zero for such a beneficiary.
    public bool Uncertain(ulong receiver)
        => _active && (_globalGap || (receiver != 0UL && _gap.Contains(receiver)));

    private void NoteReceiverGap(ulong receiver)
    {
        if (!_active || _frozen) return;
        if (receiver == 0UL) _globalGap = true; else _gap.Add(receiver);
    }

    public uint Count(ulong receiver)
        => receiver != 0UL && _counts.TryGetValue(receiver, out uint value) ? value : 0U;

    public bool Covered(ulong receiver, bool receiverInSlot, bool isMasterNow)
    {
        if (!_active || !_anchored || !_masterAtStart || _authorityLost || !_hooksComplete) return false;
        if (_globalGap || _rosterGap || !_startRosterKnown || receiver == 0UL || !receiverInSlot) return false;
        bool master = _frozen ? _frozenMaster : isMasterNow;
        if (!master || master != _masterAtStart) return false;
        if (!_startRoster.Contains(receiver) || _left.Contains(receiver)) return false;
        return !_gap.Contains(receiver);
    }

    public void Freeze()
    {
        if (!_active || _frozen) return;
        _frozen = true;
        _frozenMaster = _lastMaster;
    }

    // Compact, identity-free reason word for the bounded diagnostic line.
    public string Why(ulong receiver, bool receiverInSlot, bool isMasterNow)
    {
        if (Covered(receiver, receiverInSlot, isMasterNow)) return "covered";
        var parts = new List<string>(4);
        if (!_active || !_anchored) parts.Add("unanchored");
        if (!_masterAtStart || _authorityLost) parts.Add("authority");
        if (!_hooksComplete) parts.Add("hooks");
        if (!_startRosterKnown) parts.Add("roster-unknown");
        if (_rosterGap || _left.Contains(receiver)) parts.Add("roster");
        if (_globalGap) parts.Add("global-gap");
        if (_gap.Contains(receiver)) parts.Add("receiver-gap");
        if (receiver == 0UL || !receiverInSlot) parts.Add("seat");
        if (!_startRoster.Contains(receiver)) parts.Add("late");
        return parts.Count == 0 ? "withheld" : string.Join("+", parts);
    }

    private static bool ContainsZero(IReadOnlyList<ulong> values)
    {
        for (int i = 0; i < values.Count; i++) if (values[i] == 0UL) return true;
        return false;
    }

    private static bool Contains(IReadOnlyList<ulong> values, ulong lookup)
    {
        for (int i = 0; i < values.Count; i++) if (values[i] == lookup) return true;
        return false;
    }
}
