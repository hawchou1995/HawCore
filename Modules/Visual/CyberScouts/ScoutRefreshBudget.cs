using System;
using System.Collections.Generic;

namespace HawCore.Visual.CyberScouts;

// 多侦察者视觉刷新预算（HawCore 内置新增，不修改上游只读源工程）。
// 问题：原单体 Scheduler 让每个侦察者各自按 UpdateHz（默认 20Hz）刷新；同场 N 个侦察者时
// 同一帧内 N 个侦察者会各自刷新，帧耗时随人数线性放大，且都在同一帧集中执行。
// 方案：
//   * 按“短期活跃窗口”内的不同侦察者身份数 N 自适应降低每个侦察者的刷新上限：
//         effectiveHz = min(基准Hz, max(保底Hz, 基准Hz / N))
//     N=1 时 effectiveHz == 基准Hz（单体完全不降频）。
//   * 新加入的侦察者按槽位错开到期时间，把刷新分散到不同帧，避免同一帧集中处理。
//   * 每帧允许的处理上限按实际帧间隔动态计算：ceil(总有效频率 * 帧间隔)，至少 1；
//     60fps 时通常每帧 1 个（保持错峰），低帧率（如 10fps 2 体、15fps 8 体）时动态放宽，
//     允许多个到期者同帧处理，避免固定遍历顺序下前几个侦察者占满名额导致后几个永久挨饿。
//   * 到期被挡住的侦察者保留“等待起点”，超过一个刷新间隔后强制放行（过期有界），
//     保证任何情况下都不会被重复延期饿死。
//   * 保底频率保证人多时也不会饥饿；超过活跃窗口未再被游戏更新的侦察者被移出统计，
//     剩余侦察者立即恢复更高频率（停用及时恢复）。
//   * 活跃窗口清理按时间窗节流（每帧至多一次扫描且间隔不小于节流窗口），避免每次
//     ShouldRun 都扫描整张表造成每帧 O(n²)。清理实际发生次数公开在 PruneScans。
//   * 只决定“这次是否跳过纯视觉 Apply”，不阻断原游戏 UpdateTendrilState，不触碰碰撞/逻辑。
internal enum ScoutBudgetMode
{
    Adaptive = 0,
    Fixed = 1
}

internal readonly struct ScoutBudgetSettings
{
    internal ScoutBudgetSettings(ScoutBudgetMode mode, double minHz, double windowSeconds, bool stagger)
    {
        Mode = mode;
        MinHz = minHz;
        ActiveWindowSeconds = windowSeconds;
        Stagger = stagger;
    }

    internal ScoutBudgetMode Mode { get; }
    internal double MinHz { get; }
    internal double ActiveWindowSeconds { get; }
    internal bool Stagger { get; }

    internal static ScoutBudgetSettings Default => new(ScoutBudgetMode.Adaptive, 4.0, 1.5, true);
}

internal sealed class ScoutBudgetPolicy
{
    private const int StaggerSlots = 8;
    private const double Epsilon = 1e-9;

    // 同一 Unity 帧内各侦察者的回调时间戳可能相差几十微秒到几毫秒，小于该值视为同一帧。
    private const double FrameClusterSeconds = 0.005;

    private sealed class Entry
    {
        internal double LastSeenAt;
        internal double NextDueAt;
        internal double Interval;
        internal double DeferredSince = double.NaN;
    }

    private readonly Dictionary<long, Entry> _entries = new();
    private readonly List<long> _pruneBuffer = new();
    private ScoutBudgetSettings _settings;
    private int _nextSlot;

    private double _frameStamp = double.NaN;
    private double _lastPruneAt = double.NegativeInfinity;
    private int _frameCap = 1;
    private int _frameAllowed;

    internal ScoutBudgetPolicy(ScoutBudgetSettings settings)
    {
        _settings = settings;
    }

    internal ScoutBudgetSettings Settings => _settings;

    internal int ActiveCount => _entries.Count;

    internal double LastEffectiveHz { get; private set; }

    internal long Deferred { get; private set; }

    internal long Allowed { get; private set; }

    // 活跃窗口清理实际扫描整张表的次数（用于验证清理已按时间窗节流，而非每次调用 O(n)）。
    internal long PruneScans { get; private set; }

    internal void Configure(ScoutBudgetSettings settings)
    {
        _settings = settings;
        if (settings.Mode != ScoutBudgetMode.Adaptive)
        {
            Reset();
        }
    }

    internal void Reset()
    {
        _entries.Clear();
        _nextSlot = 0;
        _frameStamp = double.NaN;
        _lastPruneAt = double.NegativeInfinity;
        _frameCap = 1;
        _frameAllowed = 0;
        LastEffectiveHz = 0.0;
        PruneScans = 0;
    }

    internal double EffectiveHz(int activeCount, double baseHz)
    {
        if (baseHz <= 0.0)
        {
            return 0.0;
        }

        if (_settings.Mode != ScoutBudgetMode.Adaptive || activeCount <= 1)
        {
            return baseHz;
        }

        double share = baseHz / activeCount;
        double floor = _settings.MinHz > 0.0 ? _settings.MinHz : baseHz;
        double hz = Math.Max(floor, share);
        return hz > baseHz ? baseHz : hz;
    }

    internal bool ShouldRun(long scoutKey, double now, double baseHz)
    {
        if (_settings.Mode != ScoutBudgetMode.Adaptive || baseHz <= 0.0)
        {
            LastEffectiveHz = baseHz;
            Allowed++;
            return true;
        }

        double window = _settings.ActiveWindowSeconds > 0.0 ? _settings.ActiveWindowSeconds : 1.5;

        bool newFrame = double.IsNaN(_frameStamp)
            || now < _frameStamp
            || now - _frameStamp >= FrameClusterSeconds;
        if (newFrame)
        {
            double frameDt = double.IsNaN(_frameStamp) ? 0.0 : Math.Max(0.0, now - _frameStamp);
            _frameStamp = now;
            _frameAllowed = 0;
            _frameCap = ComputeFrameCap(_entries.Count, baseHz, frameDt);

            // 活跃窗口清理按时间窗节流：每帧至多进入一次，且距上次扫描不少于节流间隔。
            double pruneInterval = Math.Max(0.02, Math.Min(0.1, window * 0.05));
            if (now < _lastPruneAt || now - _lastPruneAt >= pruneInterval)
            {
                Prune(now, window, scoutKey);
                _lastPruneAt = now;
                _frameCap = ComputeFrameCap(_entries.Count, baseHz, frameDt);
            }
        }

        if (!_entries.TryGetValue(scoutKey, out Entry? entry))
        {
            entry = new Entry();
            _entries[scoutKey] = entry;
            double baseInterval = 1.0 / baseHz;
            double offset = 0.0;
            if (_settings.Stagger)
            {
                int slot = _nextSlot++ % StaggerSlots;
                offset = slot * baseInterval / StaggerSlots;
            }

            double initialHz = EffectiveHz(_entries.Count, baseHz);
            entry.LastSeenAt = now;
            entry.NextDueAt = now + offset;
            entry.Interval = initialHz > 0.0 ? 1.0 / initialHz : 0.0;
        }
        else if (now < entry.LastSeenAt)
        {
            // 时钟倒退（场景重载/重新锚定）：重新计时，立即放行一次。
            entry.LastSeenAt = now;
            entry.NextDueAt = now;
            entry.DeferredSince = double.NaN;
        }
        else
        {
            entry.LastSeenAt = now;
        }

        double hz = EffectiveHz(_entries.Count, baseHz);
        double interval = hz > 0.0 ? 1.0 / hz : 0.0;
        LastEffectiveHz = hz;

        // 间隔变长（有新侦察者加入）时保留各自到期相位，错峰不会被重新对齐；
        // 间隔变短（侦察者停用恢复）时把未来到期时间收紧到新间隔内，及时恢复高频。
        if (interval != entry.Interval)
        {
            if (interval < entry.Interval && entry.NextDueAt > now + interval)
            {
                entry.NextDueAt = now + interval;
            }

            entry.Interval = interval;
        }

        if (now + Epsilon < entry.NextDueAt)
        {
            // 只有多侦察者预算真正降低了频率才计入 Deferred；
            // 单体时这里的等待属于原有 UpdateHz 限频，不算预算跳过。
            double baseInterval = 1.0 / baseHz;
            if (interval > baseInterval + Epsilon)
            {
                Deferred++;
            }

            return false;
        }

        // 动态帧上限：60fps 时通常每帧 1 个以保持错峰；低帧率时按总预算放宽到多个到期者。
        // 过期有界：被挡超过一个刷新间隔的侦察者强制放行，不会被固定遍历顺序饿死。
        bool overdue = !double.IsNaN(entry.DeferredSince)
            && now - entry.DeferredSince >= interval - Epsilon;
        if (_frameAllowed >= _frameCap && !overdue)
        {
            if (double.IsNaN(entry.DeferredSince))
            {
                entry.DeferredSince = now;
            }

            Deferred++;
            return false;
        }

        entry.DeferredSince = double.NaN;
        entry.NextDueAt = now + interval;
        _frameAllowed++;
        Allowed++;
        return true;
    }

    // 超过短期活跃窗口未再被游戏更新的侦察者退出统计（当前侦察者除外，时钟倒退时跳过）。
    private void Prune(double now, double window, long currentKey)
    {
        PruneScans++;
        _pruneBuffer.Clear();
        foreach (KeyValuePair<long, Entry> pair in _entries)
        {
            if (pair.Key == currentKey)
            {
                continue;
            }

            double idle = now - pair.Value.LastSeenAt;
            if (idle > window)
            {
                _pruneBuffer.Add(pair.Key);
            }
        }

        for (int i = 0; i < _pruneBuffer.Count; i++)
        {
            _entries.Remove(_pruneBuffer[i]);
        }
    }

    private int ComputeFrameCap(int activeCount, double baseHz, double frameDt)
    {
        if (activeCount <= 0 || frameDt <= 0.0)
        {
            return 1;
        }

        double hz = EffectiveHz(activeCount, baseHz);
        double perFrame = hz * activeCount * frameDt;
        if (perFrame <= 1.0 + Epsilon)
        {
            return 1;
        }

        int cap = (int)Math.Ceiling(perFrame - Epsilon);
        return cap < 1 ? 1 : cap;
    }
}
