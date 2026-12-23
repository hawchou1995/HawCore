using System;
using System.IO;
using BepInEx.Configuration;

namespace HawCore;

// One module's settings entry. The master switch lives in the module's own global config file
// (%USERPROFILE%/AppData/LocalLow/GTFO_HawCore/<id>.cfg) under [HawCore] Enabled.
// Enabled is the persisted target state; Active is the state the running code may act on:
// non-restart modules follow Enabled immediately, restart-required modules keep their initial value.
public sealed class HawModule
{
    private readonly object gate = new();
    private readonly ConfigEntry<bool> enabledEntry;
    private bool lastEnabled;
    private bool active;
    private long lastWriteTicks = -1;
    private long lastLength = -1;

    internal HawModule(string id, string name, string category, string description, bool restartRequired, ConfigFile config, ConfigEntry<bool> enabledEntry)
    {
        Id = id;
        Name = name;
        Category = category;
        Description = description;
        RestartRequired = restartRequired;
        Config = config;
        this.enabledEntry = enabledEntry;
        lastEnabled = enabledEntry.Value;
        active = lastEnabled;
    }

    public string Id { get; }

    public string Name { get; }

    public string Category { get; }

    public string Description { get; }

    public bool RestartRequired { get; }

    public ConfigFile Config { get; }

    public bool Enabled
    {
        get
        {
            lock (gate)
            {
                return enabledEntry.Value;
            }
        }
        set
        {
            bool notify;
            bool valueNow;
            lock (gate)
            {
                var current = enabledEntry.Value;
                if (current == value)
                {
                    return;
                }

                try
                {
                    enabledEntry.Value = value;
                    Config.Save();
                }
                catch (Exception ex)
                {
                    // 保存失败必须恢复旧值并保持 Active/事件不变，不能误报切换成功；
                    // 设置界面通过捕获该异常显示中文错误提示。
                    try
                    {
                        enabledEntry.Value = current;
                    }
                    catch
                    {
                        // Best effort: keep the previous in-memory value when possible.
                    }

                    HawSettings.ReportError($"[HawCore] module '{Id}' failed to persist Enabled: {ex.GetType().Name}: {ex.Message}");
                    throw new InvalidOperationException($"module '{Id}' failed to persist Enabled: {ex.Message}", ex);
                }

                valueNow = enabledEntry.Value;
                if (valueNow == current)
                {
                    return;
                }

                lastEnabled = valueNow;
                if (!RestartRequired)
                {
                    active = valueNow;
                }

                CaptureFileStampLocked();
                notify = true;
            }

            if (notify)
            {
                RaiseEnabledChanged(valueNow);
            }
        }
    }

    public bool Active
    {
        get
        {
            lock (gate)
            {
                return active;
            }
        }
    }

    public event Action<bool>? EnabledChanged;

    private bool runtimeBound;

    // Main-thread registration and polling. A stopped runtime stays subscribed so a module
    // disabled at launch can start later. Only the final plugin unload detaches the callbacks.
    internal void BindRuntime(Action start, Action stop)
    {
        if (runtimeBound) return;
        runtimeBound = true;
        bool running = false;

        void Stop()
        {
            running = false;
            try { stop(); }
            catch (Exception ex) { HawSettings.ReportError($"[HawCore] {Id} stop failed: {ex}"); }
        }

        void Apply(bool enabled)
        {
            if (enabled == running) return;
            if (!enabled)
            {
                Stop();
                return;
            }
            try
            {
                start();
                running = true;
            }
            catch (Exception ex)
            {
                lock (gate) active = false;
                Stop(); // start may already have installed some hooks
                HawSettings.ReportError($"[HawCore] {Id} start failed: {ex}");
            }
        }

        EnabledChanged += Apply;
        HawSettings.OnUnload(() =>
        {
            EnabledChanged -= Apply;
            runtimeBound = false;
            if (running) Stop();
        });
        Apply(Active);
    }

    internal string ConfigPath => Config.ConfigFilePath;

    // Records the on-disk stamp so our own Save is not mistaken for an external edit.
    internal void CaptureFileStamp()
    {
        lock (gate)
        {
            CaptureFileStampLocked();
        }
    }

    // Returns true when the config file changed on disk since the last capture/reload.
    internal bool HasFileChanged()
    {
        lock (gate)
        {
            try
            {
                var info = new FileInfo(Config.ConfigFilePath);
                if (!info.Exists)
                {
                    return false;
                }

                return info.LastWriteTimeUtc.Ticks != lastWriteTicks || info.Length != lastLength;
            }
            catch
            {
                return false;
            }
        }
    }

    // Reloads this module's own config file and syncs Enabled/Active. Never throws: a broken file
    // is recorded and isolated so other modules and the main thread keep running.
    internal void ReloadFromDisk()
    {
        var notify = false;
        var valueNow = false;
        lock (gate)
        {
            try
            {
                Config.Reload();
            }
            catch (Exception ex)
            {
                HawSettings.ReportError($"[HawCore] module '{Id}' config reload failed: {ex.GetType().Name}: {ex.Message}");
                // Skip the broken revision; the next external write changes the stamp and retries.
                CaptureFileStampLocked();
                return;
            }

            valueNow = enabledEntry.Value;
            if (valueNow != lastEnabled)
            {
                lastEnabled = valueNow;
                if (!RestartRequired)
                {
                    active = valueNow;
                }

                notify = true;
            }

            CaptureFileStampLocked();
        }

        if (notify)
        {
            RaiseEnabledChanged(valueNow);
        }
    }

    private void RaiseEnabledChanged(bool value)
    {
        var handler = EnabledChanged;
        if (handler == null)
        {
            return;
        }

        foreach (var single in handler.GetInvocationList())
        {
            try
            {
                ((Action<bool>)single)(value);
            }
            catch (Exception ex)
            {
                HawSettings.ReportError($"[HawCore] module '{Id}' EnabledChanged handler failed: {ex.GetType().Name}: {ex.Message}");
            }
        }
    }

    private void CaptureFileStampLocked()
    {
        try
        {
            var info = new FileInfo(Config.ConfigFilePath);
            if (info.Exists)
            {
                lastWriteTicks = info.LastWriteTimeUtc.Ticks;
                lastLength = info.Length;
            }
            else
            {
                lastWriteTicks = -1;
                lastLength = -1;
            }
        }
        catch
        {
            lastWriteTicks = -1;
            lastLength = -1;
        }
    }
}
