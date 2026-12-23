using System;

namespace RFFPlus
{
    /// <summary>可注入的时钟（测试里用假时钟，生产用 Stopwatch）。</summary>
    public interface IClock
    {
        long NowMs { get; }
    }

    /// <summary>单调时钟：不受系统时间跳变影响。</summary>
    public sealed class StopwatchClock : IClock
    {
        private static readonly System.Diagnostics.Stopwatch Watch = System.Diagnostics.Stopwatch.StartNew();

        public long NowMs
        {
            get { return Watch.ElapsedMilliseconds; }
        }
    }

    /// <summary>可注入的日志出口（生产写 BepInEx，测试写列表）。</summary>
    public interface ILogSink
    {
        void Info(string line);
        void Warn(string line);
    }

    /// <summary>
    /// 配置热重载可靠性（1.0.5，纯逻辑、可注入时钟/文件读取/重载动作，因此可被测试直接执行）。
    ///
    /// 1.0.4 的问题：<c>FileSystemWatcher</c> 触发一次 <c>Config.Reload()</c>，失败只打一条 Warning
    /// （不重试、也没有任何"最终生效值"结论）。Survival 日志里 2595/2942/3004 三次失败，磁盘已是
    /// 免伤=True/反伤=False/反伤致死=True，而游戏内最后一次成功应用的仍是旧值。
    ///
    /// 1.0.5 的保证：
    ///   1) <b>失败必重试</b>：200/400/800/1600/3200ms 退避，共 5 次；用尽后保持 pending 并按最长退避继续
    ///      尝试（不会静默放弃）；
    ///   2) <b>节流补读兜底</b>：每次伤害决策前最多每 1 秒读一次配置文件 mtime，**只有 mtime 真的换成没见过的新值**
    ///      才重新武装（否则会把退避进度每秒打回起点，使退避与 exhausted 分支永远不可达）；
    ///   3) <b>串行化</b>：watcher 线程 / 重试定时器线程 / 游戏线程都只能通过本类的锁进入，
    ///      因此 <c>Config.Reload()</c> 与状态读写不会并发；
    ///   4) <b>结果可见</b>：成功/失败都写无条件日志；成功时附带完整生效值，并用"重载前后的取值指纹"
    ///      识别"文件变了但生效值没变"（部分损坏行不会抛异常）——<c>file-changed</c> 打 Warn；
    ///      而"文件根本没变"（watcher 噪声）只打 Info，不占 Warning（1.0.6）；
    ///   5) <b>非法倍率</b>：友伤倍率 ≤0（按 1）与反伤倍率 NaN/∞（按 0）都会在决策层归一，加载/重载时告警一次。
    ///   6) <b>决策路径零重载</b>：<c>BeforeDecision()</c>（每次伤害决策都调用）只读一次 mtime 并置 pending，
    ///      <b>绝不</b>调用 <c>Config.Reload()</c>；重载只由 watcher 线程（<c>NotifyChanged</c>）或
    ///      200ms 定时器（<c>Tick</c>）执行，避免游戏线程在 cfg 被占用/退避期间每次开枪都做一次文件 I/O；
    ///   7) <b>快照一致</b>：<c>ReadSnapshot</c> 在读配置时持同一把锁，因此一次决策读到的多个值一定是
    ///      "重载前"或"重载后"的完整一组，不会新旧混合。
    /// </summary>
    public sealed class HotReloadCoordinator
    {
        /// <summary>失败重试的退避序列（毫秒）。</summary>
        public static readonly int[] BackoffMs = { 200, 400, 800, 1600, 3200 };

        /// <summary>mtime 兜底探针的最小间隔（毫秒，≤1 次/秒）。</summary>
        public const long ProbeIntervalMs = 1000;

        private const long Never = long.MaxValue;

        private readonly object _gate = new object();
        private readonly IClock _clock;
        private readonly Func<long?> _readMtimeMs;
        private readonly Func<bool> _attemptReload;
        private readonly ILogSink _log;
        private readonly Func<string> _describeEffective;

        /// <summary>最近一次成功应用（或初始化时读到）的 mtime。</summary>
        private long? _appliedMtimeMs;

        /// <summary>已经据此武装过一轮重载的 mtime：同一个 mtime 不会把退避打回起点。</summary>
        private long? _seenMtimeMs;

        private long _nextAttemptAtMs = Never;
        private long _lastProbeMs;
        private bool _probedOnce;
        private int _attemptCount;
        private bool _pending;

        public HotReloadCoordinator(
            IClock clock,
            Func<long?> readMtimeMs,
            Func<bool> attemptReload,
            ILogSink log,
            Func<string> describeEffective)
        {
            if (clock == null) throw new ArgumentNullException(nameof(clock));
            if (attemptReload == null) throw new ArgumentNullException(nameof(attemptReload));

            _clock = clock;
            _readMtimeMs = readMtimeMs;
            _attemptReload = attemptReload;
            _log = log;
            _describeEffective = describeEffective;
            _appliedMtimeMs = SafeMtime();
            _seenMtimeMs = _appliedMtimeMs;
        }

        /// <summary>是否还有未完成的重载（生产据此决定重试定时器是否有事可做）。</summary>
        public bool IsPending
        {
            get { lock (_gate) { return _pending; } }
        }

        /// <summary>本轮变更事件已经尝试过的次数（诊断/测试用）。</summary>
        public int AttemptCount
        {
            get { lock (_gate) { return _attemptCount; } }
        }

        /// <summary>最近一次成功应用（或初始化时读到）的 mtime。</summary>
        public long? AppliedMtimeMs
        {
            get { lock (_gate) { return _appliedMtimeMs; } }
        }

        /// <summary>下一次退避到期时间（诊断/测试用；无待办时为 long.MaxValue）。</summary>
        public long NextAttemptAtMs
        {
            get { lock (_gate) { return _nextAttemptAtMs; } }
        }

        /// <summary>watcher 通知：文件刚被动过，立刻尝试一次（新一轮退避从第一次开始）。</summary>
        public void NotifyChanged()
        {
            lock (_gate)
            {
                long? mtime = SafeMtime();
                if (mtime.HasValue) _seenMtimeMs = mtime;

                BeginPendingLocked();
                TickLocked();
            }
        }

        /// <summary>
        /// 伤害决策前的兜底探针（**决策路径**：每次伤害都要调用，所以必须廉价）。
        /// ≤1 次/秒读一次 mtime；只有出现**没见过的**新 mtime 才重新武装。
        ///
        /// <b>决策路径零重载</b>：本方法只做 mtime 比较 + 置 pending，<b>绝不</b>调用 <c>Config.Reload()</c>。
        /// 1.0.5 之前这里会在游戏线程、持锁、且退避期间每次开枪都做一次文件重载（cfg 被占用时就是每次开枪一次失败 I/O）。
        /// 真正的重载只由 <see cref="NotifyChanged"/>（watcher 线程）或 <see cref="Tick"/>（200ms 定时器）执行。
        /// </summary>
        /// <returns>本次是否**新武装**了一轮重载（mtime 变成了没见过的新值）。</returns>
        public bool BeforeDecision()
        {
            lock (_gate)
            {
                long now = _clock.NowMs;
                if (_probedOnce && now - _lastProbeMs < ProbeIntervalMs) return false;

                _probedOnce = true;
                _lastProbeMs = now;

                long? mtime = SafeMtime();
                bool differsFromApplied = mtime.HasValue && (!_appliedMtimeMs.HasValue || mtime.Value != _appliedMtimeMs.Value);
                bool unseen = mtime.HasValue && (!_seenMtimeMs.HasValue || mtime.Value != _seenMtimeMs.Value);

                // 已见过同一个 mtime：之前多次尝试都失败，保持 pending 与退避进度，交给 Tick 继续。
                if (!differsFromApplied || !unseen) return false;

                // 文件真的换成了新版本 → 重新武装（退避从第一次开始）。
                _seenMtimeMs = mtime;
                BeginPendingLocked();
                return true;
            }
        }

        /// <summary>
        /// 唯一执行重载尝试的入口（退避到期才真的调 <c>Config.Reload()</c>）。
        /// 生产由 200ms 定时器调用；<b>测试直接同步调用</b>（确定性注入路径，不需要真实定时器/线程）；
        /// watcher 线程走 <see cref="NotifyChanged"/>（先武装再 Tick）。
        /// </summary>
        public bool Tick()
        {
            lock (_gate) { return TickLocked(); }
        }

        /// <summary>
        /// 在热重载锁内执行一次读取：保证一次决策读到的多个配置值来自同一个版本
        /// （不会和 <c>Config.Reload()</c> 交错成"新旧混合快照"）。
        /// 委托里不得再回调本协调器（会自锁）。
        /// </summary>
        public T ReadSnapshot<T>(Func<T> read)
        {
            if (read == null) return default(T);
            lock (_gate) { return read(); }
        }

        /// <summary>测试接缝：当前线程是否持有本协调器的锁（用来证明快照读取真的发生在锁内）。</summary>
        internal bool IsLockHeld
        {
            get { return System.Threading.Monitor.IsEntered(_gate); }
        }

        /// <summary>退避到期才真的尝试一次（调用者必须已持锁：watcher / 定时器 / 测试）。</summary>
        private bool TickLocked()
        {
            if (!_pending) return false;
            if (_clock.NowMs < _nextAttemptAtMs) return false;

            _attemptCount++;
            int attempt = _attemptCount;
            string before = Describe();

            bool ok;
            string failure = null;
            try
            {
                ok = _attemptReload();
            }
            catch (Exception error)
            {
                ok = false;
                failure = error.GetType().Name + ": " + error.Message;
            }

            if (ok)
            {
                string after = Describe();
                long? mtime = SafeMtime();
                bool fileChanged = !mtime.HasValue || !_appliedMtimeMs.HasValue || mtime.Value != _appliedMtimeMs.Value;

                if (mtime.HasValue)
                {
                    _appliedMtimeMs = mtime;
                    _seenMtimeMs = mtime;
                }

                _pending = false;
                _nextAttemptAtMs = Never;

                // item 5：文件变了但取值指纹没变 → 大概率有行解析失败但没抛异常，必须明确告警。
                string detail = null;
                if (!string.IsNullOrEmpty(before) && before == after)
                    detail = fileChanged ? "effective-unchanged:file-changed" : "effective-unchanged:file-unchanged";

                LogSuccess(attempt, after, detail);
                _attemptCount = 0;
                return true;
            }

            if (_attemptCount < BackoffMs.Length)
            {
                _nextAttemptAtMs = _clock.NowMs + BackoffMs[_attemptCount - 1];
                LogFailure(attempt, failure ?? "reload-returned-false", false);
            }
            else
            {
                // 退避序列用尽：保持 pending，按最长退避继续尝试（绝不静默放弃）。
                _nextAttemptAtMs = _clock.NowMs + BackoffMs[BackoffMs.Length - 1];
                LogFailure(attempt, (failure ?? "reload-returned-false") + ";backoff-exhausted", true);
                _attemptCount = BackoffMs.Length - 1;
            }

            return true;
        }

        private void BeginPendingLocked()
        {
            _pending = true;
            _attemptCount = 0;
            _nextAttemptAtMs = 0; // 立刻
        }

        private long? SafeMtime()
        {
            if (_readMtimeMs == null) return null;
            try { return _readMtimeMs(); }
            catch { return null; }
        }

        private string Describe()
        {
            if (_describeEffective == null) return null;
            try { return _describeEffective(); }
            catch (Exception error) { return "describe-failed:" + error.GetType().Name; }
        }

        private void LogSuccess(int attempt, string effective, string detail)
        {
            try { Diag.Reload("config", attempt, true, detail, effective); } catch { }

            if (_log != null)
            {
                try
                {
                    _log.Info("[RFFPlus] 配置热重载 成功 (第 " + attempt + " 次)：" + (effective ?? string.Empty));
                }
                catch { }
            }

            if (detail != null && _log != null)
            {
                // 只有"文件确实变了但生效值没变"才可能是写坏了行（值得 Warning）。
                // 文件根本没变（编辑器只触碰了 watcher 通知 / 事件抖动）不是问题，降为 Info（1.0.6）。
                bool suspicious = detail.EndsWith("file-changed", StringComparison.Ordinal);
                try
                {
                    string line = "[RFFPlus] 配置热重载 成功但生效值未变化（" + detail + "）："
                        + (effective ?? string.Empty)
                        + (suspicious
                            ? " —— 若刚改过配置，请检查是否有行写坏/被占用。"
                            : " —— 文件本身没有变化（watcher 噪声），无需处理。");
                    if (suspicious) _log.Warn(line); else _log.Info(line);
                }
                catch { }
            }
        }

        private void LogFailure(int attempt, string detail, bool exhausted)
        {
            try { Diag.Reload("config", attempt, false, detail, null); } catch { }

            if (_log == null) return;
            try
            {
                string line = "[RFFPlus] 配置热重载 失败 (第 " + attempt + " 次)：" + detail;
                if (exhausted) line += " —— 退避序列已用尽，将继续按最长间隔重试";
                _log.Warn(line);
            }
            catch { }
        }
    }
}
