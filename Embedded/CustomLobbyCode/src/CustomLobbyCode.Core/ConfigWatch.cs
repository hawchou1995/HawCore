using System;
using System.IO;
using System.Threading;

namespace CustomLobbyCode.Core
{
    /// <summary>
    /// The "the file changed" flag shared between the watcher thread and the main thread.
    /// <para>The watcher thread only ever calls <see cref="Notify"/>, which stores a timestamp: no file is read
    /// there. The main thread calls <see cref="TryTake"/> once per pumped frame, which is a few field reads and,
    /// only when something is actually pending, a single true. Nothing here touches the filesystem.</para>
    /// <para><see cref="SettleTicks"/> makes a burst of events (an editor writing a temporary file and renaming it
    /// over the target, or a user hitting save twice) collapse into one apply that happens after the last event.
    /// <see cref="Arm"/> schedules a bounded retry without spinning on the file.</para>
    /// </summary>
    public sealed class ConfigChangeSignal
    {
        private readonly object _gate = new object();
        private long _dueAt;
        private bool _pending;
        private long _notifyCount;

        /// <summary>How long the signal has to be quiet before it may be taken. 0 applies immediately.</summary>
        public long SettleTicks { get; set; } = TimeSpan.TicksPerMillisecond * 120;

        /// <summary>True while a change is waiting to be applied.</summary>
        public bool IsPending { get { lock (_gate) return _pending; } }

        /// <summary>How many notifications arrived, for diagnostics (never used as a decision).</summary>
        public long NotifyCount { get { lock (_gate) return _notifyCount; } }

        /// <summary>Called from the watcher thread: the change is due now. Cheap and safe to call from anywhere.</summary>
        public void Notify(long nowTicks) => Arm(nowTicks);

        /// <summary>
        /// Marks the signal pending and refuses to hand it out before <paramref name="notBeforeTicks"/>. Used for the
        /// bounded retry after a configuration file that could not be read yet.
        /// </summary>
        public void Arm(long notBeforeTicks)
        {
            lock (_gate)
            {
                _pending = true;
                _dueAt = notBeforeTicks;
                _notifyCount++;
            }
        }

        /// <summary>
        /// True exactly once per settled change. A retry that is not due yet, or a change still inside the settle
        /// window, stays pending so the newest state on disk wins instead of a half written one.
        /// </summary>
        public bool TryTake(long nowTicks)
        {
            lock (_gate)
            {
                if (!_pending) return false;
                if (nowTicks < _dueAt) return false;                               // not due yet (armed retry)
                long settle = SettleTicks;
                if (settle > 0 && nowTicks - _dueAt < settle) return false;        // still settling
                _pending = false;
                return true;
            }
        }

        /// <summary>Drops a pending change (used when the pipeline is detached).</summary>
        public void Forget()
        {
            lock (_gate) _pending = false;
        }
    }

    /// <summary>
    /// Watches the plugin's own configuration file and raises <see cref="ConfigChangeSignal"/> on every change.
    ///
    /// The directory is watched rather than the file, because an editor's "write temporary file, then rename over the
    /// target" is reported as a rename/create on the directory and not always as a change of the original file name.
    /// Only events for this exact file name are taken, so the log files and other mods' configs in the same folder
    /// stay silent. Nothing is read here — the callback only records a timestamp.
    /// </summary>
    public sealed class ConfigFileWatcher : IDisposable
    {
        private readonly FileSystemWatcher _watcher;
        private readonly string _fileName;
        private bool _disposed;
        private string _lastError;

        public ConfigFileWatcher(string path)
        {
            Signal = new ConfigChangeSignal();
            if (string.IsNullOrEmpty(path)) return;
            string directory = Path.GetDirectoryName(path);
            string fileName = Path.GetFileName(path);
            if (string.IsNullOrEmpty(directory) || string.IsNullOrEmpty(fileName)) return;

            try
            {
                if (!Directory.Exists(directory)) return;
                _fileName = fileName;
                _watcher = new FileSystemWatcher(directory)
                {
                    IncludeSubdirectories = false,
                    NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName
                                   | NotifyFilters.CreationTime,
                    // Empty filter = every file; the name is matched below so a rename over the target is caught too.
                    Filter = string.Empty,
                    InternalBufferSize = 32 * 1024,
                };
                _watcher.Changed += OnChanged;
                _watcher.Created += OnChanged;
                _watcher.Deleted += OnChanged;
                _watcher.Renamed += OnRenamed;
                _watcher.Error += OnError;
                _watcher.EnableRaisingEvents = true;
            }
            catch (Exception ex)
            {
                // The menu reader can fall back to a bounded poll when the operating system watch is unavailable.
                _lastError = ex.GetType().Name + ": " + ex.Message;
                try { _watcher?.Dispose(); } catch (Exception) { }
                _watcher = null;
            }
        }

        public ConfigChangeSignal Signal { get; }

        /// <summary>True when the operating system watch is live.</summary>
        public bool IsWatching => _watcher != null && LastError == null && _watcher.EnableRaisingEvents;

        /// <summary>Startup or runtime error reported by the watcher.</summary>
        public string LastError => Volatile.Read(ref _lastError);

        /// <summary>Current time in the unit <see cref="ConfigChangeSignal"/> expects.</summary>
        public static long NowTicks() => DateTime.UtcNow.Ticks;

        private bool Matches(string fullPath)
        {
            if (string.IsNullOrEmpty(fullPath) || string.IsNullOrEmpty(_fileName)) return false;
            return string.Equals(Path.GetFileName(fullPath), _fileName, StringComparison.OrdinalIgnoreCase);
        }

        private void OnChanged(object sender, FileSystemEventArgs e)
        {
            if (!Matches(e.FullPath)) return;
            Signal.Notify(NowTicks());
        }

        private void OnRenamed(object sender, RenamedEventArgs e)
        {
            // A temporary file renamed onto our name and our name renamed away are both interesting.
            if (!Matches(e.FullPath) && !Matches(e.OldFullPath)) return;
            Signal.Notify(NowTicks());
        }

        private void OnError(object sender, ErrorEventArgs e)
        {
            Exception error = e.GetException();
            if (!(error is InternalBufferOverflowException))
                Volatile.Write(ref _lastError, error.GetType().Name + ": " + error.Message);
            Signal.Notify(NowTicks());
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try
            {
                if (_watcher != null)
                {
                    _watcher.EnableRaisingEvents = false;
                    _watcher.Changed -= OnChanged;
                    _watcher.Created -= OnChanged;
                    _watcher.Deleted -= OnChanged;
                    _watcher.Error -= OnError;
                    _watcher.Renamed -= OnRenamed;
                    _watcher.Dispose();
                }
            }
            catch (Exception) { }
            Signal.Forget();
        }
    }
}
