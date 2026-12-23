using System;

namespace HawCore;

/// <summary>What one frame of a sharing drain may do. <see cref="None"/> is the frame that touches nothing.</summary>
[Flags]
public enum HawShareWork
{
    /// <summary>Nothing at all: no session read, no publish, no roster, no datagram.</summary>
    None = 0,

    /// <summary>One native session read is allowed on this frame (never more than one).</summary>
    ProbeScope = 1,

    /// <summary>The current random value may be offered to the lobby (the ledger decides whether a write happens).</summary>
    Publish = 2,

    /// <summary>The published capabilities of the session may be read (fixed rhythm, never per frame).</summary>
    RefreshRoster = 4,

    /// <summary>Datagrams may be drained, within the read count and the empty-poll quota.</summary>
    Poll = 8,
}

/// <summary>
/// The per-frame budget of a sharing transport, and the only thing between a Unity frame and a native Steam call.
/// Bounds the native session read to one probe per interval and caches the answer, so a drain costs no Steam call at
/// all while this machine is in no session; carries the counters the regression compares against per-frame cost.
/// </summary>
public sealed class HawProbeBudget
{
    /// <summary>Longest a frame may wait before the session is re-read. A peer that just joined is addressed within it.</summary>
    public const float ScopeProbeIntervalSeconds = 0.5f;

    private readonly float _interval;
    private float _lastNow;
    private float _nextProbe;
    private bool _armed;

    public HawProbeBudget(float scopeProbeIntervalSeconds = ScopeProbeIntervalSeconds)
    {
        _interval = scopeProbeIntervalSeconds > 0f ? scopeProbeIntervalSeconds : ScopeProbeIntervalSeconds;
    }

    /// <summary>Whether the last probe found a live Steam session for this machine.</summary>
    public bool InSession { get; private set; }

    /// <summary>Native session reads this budget allowed (one per interval at most).</summary>
    public int ScopeProbes { get; private set; }

    /// <summary>Frames the drain spent on nothing but this decision.</summary>
    public int SuppressedFrames { get; private set; }

    /// <summary>Times a probed frame found a session.</summary>
    public int SessionEntries { get; private set; }

    /// <summary>Times a probed frame found none.</summary>
    public int SessionExits { get; private set; }

    /// <summary>
    /// Whether this frame may spend a native session read. True at most once per interval; a clock that went backwards
    /// (a scene or domain reload restarts the game's own realtime clock) re-arms the gate.
    /// </summary>
    public bool ShouldProbeScope(float now)
    {
        if (_armed && now < _lastNow)
        {
            _armed = false;
            InSession = false;
        }

        _lastNow = now;

        if (_armed && now < _nextProbe)
        {
            SuppressedFrames++;
            return false;
        }

        _armed = true;
        _nextProbe = now + _interval;
        ScopeProbes++;
        return true;
    }

    /// <summary>Records the answer of a probe that <see cref="ShouldProbeScope"/> allowed.</summary>
    public void RecordScope(bool inSession)
    {
        if (inSession == InSession)
            return;

        InSession = inSession;
        if (inSession)
            SessionEntries++;
        else
            SessionExits++;
    }

    /// <summary>
    /// Records a probe that a command (or a level-exit transition) forced between two interval frames: a command must
    /// never act on a cached answer, but it must not double the reads either.
    /// </summary>
    public void RecordForcedProbe(float now, bool inSession)
    {
        _armed = true;
        _lastNow = now;
        _nextProbe = now + _interval;
        ScopeProbes++;
        RecordScope(inSession);
    }
}

/// <summary>
/// The whole per-frame budget of a sharing drain, decided from cheap managed state only.
/// <para>
/// The drain runs once per frame for the whole life of the consumer, but sharing exists only while the caller says its
/// phase is active (for ItemMarker: inside a level that has at least one installed machine, and not while a checkpoint
/// rollback is under way). While inactive the answer is <see cref="HawShareWork.None"/> and the drain returns without
/// a single native call.
/// </para>
/// <para>
/// While active the work is put on fixed rhythms: the session is re-read at most once per
/// <see cref="MaintenanceIntervalSeconds"/>, the capability is offered and the roster rebuilt on that same rhythm
/// (plus one frame after a rotation or a lobby change, so a fresh value never waits), and the P2P channel is only read
/// when at least one peer published the feature's capability. Empty polling has an explicit quota: after
/// <see cref="EmptyPollBurst"/> consecutive polls that produced nothing, the channel is read on the slower
/// <see cref="IdlePollIntervalSeconds"/> rhythm; a scan arriving or the peer set changing restores the full rhythm.
/// </para>
/// </summary>
public sealed class HawShareGate
{
    /// <summary>Rhythm of the session read, the capability publish and the roster rebuild, in seconds.</summary>
    public const float MaintenanceIntervalSeconds = 0.5f;

    /// <summary>Full-rhythm polls that may come back empty before the channel is read on the slow rhythm instead.</summary>
    public const int EmptyPollBurst = 30;

    /// <summary>Rhythm the channel is read on while it is idle - the explicit empty-poll quota, in seconds.</summary>
    public const float IdlePollIntervalSeconds = 0.25f;

    private readonly HawProbeBudget _probe;
    private readonly float _maintenanceInterval;

    private float _maintenanceLastNow;
    private float _nextMaintenance;
    private bool _maintenanceArmed;

    private int _rosterEpoch = -1;
    private int _installedPeers = -1;

    private int _consecutiveEmptyPolls;
    private bool _pollBackedOff;
    private float _backoffArmedAt;
    private float _nextIdlePoll;

    public HawShareGate()
        : this(new HawProbeBudget(), MaintenanceIntervalSeconds)
    {
    }

    public HawShareGate(HawProbeBudget probe, float maintenanceIntervalSeconds)
    {
        _probe = probe ?? new HawProbeBudget();
        _maintenanceInterval = maintenanceIntervalSeconds > 0f ? maintenanceIntervalSeconds : MaintenanceIntervalSeconds;
    }

    /// <summary>Native session reads this gate allowed (one per maintenance rhythm, plus any a command forced).</summary>
    public int ScopeProbes => _probe.ScopeProbes;

    /// <summary>Frames the gate refused to probe, i.e. frames answered from managed state alone.</summary>
    public int SuppressedProbeFrames => _probe.SuppressedFrames;

    /// <summary>Frames whose decision was <see cref="HawShareWork.None"/>: no native call of any kind.</summary>
    public int FramesWithoutWork { get; private set; }

    /// <summary>Frames a session read was allowed on.</summary>
    public int ProbeFrames { get; private set; }

    /// <summary>Frames the capability was offered / the roster rebuilt on.</summary>
    public int MaintenanceFrames { get; private set; }

    /// <summary>Frames the P2P channel was read on.</summary>
    public int PollFrames { get; private set; }

    /// <summary>Frames an idle-channel poll was refused by the empty-poll quota.</summary>
    public int QuotaSuppressedFrames { get; private set; }

    /// <summary>Consecutive polls that came back without a complete payload.</summary>
    public int ConsecutiveEmptyPolls => _consecutiveEmptyPolls;

    /// <summary>Times the burst was spent and the slow idle rhythm took over.</summary>
    public int Backoffs { get; private set; }

    /// <summary>Times a payload arriving (or a roster change) restored the full rhythm.</summary>
    public int Recoveries { get; private set; }

    /// <summary>True while the channel is read on the slow idle rhythm.</summary>
    public bool IsBackedOff => _pollBackedOff;

    /// <summary>
    /// The decision for one frame. <paramref name="active"/> and <paramref name="recallInProgress"/> are the cached
    /// state the caller's game events left behind; <paramref name="inSession"/>, <paramref name="installedPeers"/> and
    /// <paramref name="rosterEpoch"/> are the transport's cached answers; <paramref name="publishPending"/> says the
    /// remembered value is not the current one. No game or Steam type is read here.
    /// </summary>
    public HawShareWork Decide(
        float now,
        bool active,
        bool recallInProgress,
        bool inSession,
        bool publishPending,
        int installedPeers,
        int rosterEpoch)
    {
        if (recallInProgress || !active)
        {
            ForgetEmptyPolls();
            FramesWithoutWork++;
            return HawShareWork.None;
        }

        if (rosterEpoch != _rosterEpoch || installedPeers != _installedPeers)
        {
            _rosterEpoch = rosterEpoch;
            _installedPeers = installedPeers;
            if (_pollBackedOff)
                Recoveries++;

            _consecutiveEmptyPolls = 0;
            _pollBackedOff = false;
        }

        var work = HawShareWork.None;

        bool probeDue = _probe.ShouldProbeScope(now);
        if (probeDue)
        {
            ProbeFrames++;
            work |= HawShareWork.ProbeScope;
        }

        bool maintenanceDue = MaintenanceDue(now);
        if (probeDue || (inSession && (maintenanceDue || publishPending)))
        {
            if (maintenanceDue || probeDue)
            {
                _maintenanceArmed = true;
                _maintenanceLastNow = now;
                _nextMaintenance = now + _maintenanceInterval;
                work |= HawShareWork.RefreshRoster;
            }

            MaintenanceFrames++;
            work |= HawShareWork.Publish;
        }

        if (inSession && installedPeers > 0)
        {
            if (PollDue(now))
            {
                PollFrames++;
                work |= HawShareWork.Poll;
            }
            else
            {
                QuotaSuppressedFrames++;
            }
        }
        else
        {
            ForgetEmptyPolls();
        }

        if (work == HawShareWork.None)
            FramesWithoutWork++;

        return work;
    }

    /// <summary>Records the answer of a session read the gate allowed on this frame.</summary>
    public void NoteProbe(float now, bool inSession) => _probe.RecordScope(inSession);

    /// <summary>Records a session read a command (or an exit transition) forced between two rhythm frames.</summary>
    public void NoteForcedProbe(float now, bool inSession)
    {
        _probe.RecordForcedProbe(now, inSession);
        _maintenanceArmed = true;
        _maintenanceLastNow = now;
        _nextMaintenance = now + _maintenanceInterval;
    }

    /// <summary>Records what one allowed poll produced.</summary>
    public void NotePoll(float now, bool arrived)
    {
        if (arrived)
        {
            if (_pollBackedOff)
                Recoveries++;

            _consecutiveEmptyPolls = 0;
            _pollBackedOff = false;
            return;
        }

        if (_pollBackedOff)
            return;

        _consecutiveEmptyPolls++;
        if (_consecutiveEmptyPolls < EmptyPollBurst)
            return;

        _pollBackedOff = true;
        _backoffArmedAt = now;
        _nextIdlePoll = now + IdlePollIntervalSeconds;
        Backoffs++;
    }

    private bool MaintenanceDue(float now)
    {
        if (_maintenanceArmed && now < _maintenanceLastNow)
        {
            _maintenanceArmed = false;
            return true;
        }

        _maintenanceLastNow = now;
        return !_maintenanceArmed || now >= _nextMaintenance;
    }

    private bool PollDue(float now)
    {
        if (!_pollBackedOff)
            return true;

        if (now < _backoffArmedAt)
        {
            _pollBackedOff = false;
            _consecutiveEmptyPolls = 0;
            Recoveries++;
            return true;
        }

        if (now < _nextIdlePoll)
            return false;

        _nextIdlePoll = now + IdlePollIntervalSeconds;
        return true;
    }

    private void ForgetEmptyPolls()
    {
        _consecutiveEmptyPolls = 0;
        _pollBackedOff = false;
    }
}
