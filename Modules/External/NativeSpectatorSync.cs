using System;
using System.Collections.Generic;
using BepInEx.Configuration;

namespace HawCore.External;

/// <summary>
/// 把 NativeSpectator 核心已绑定的英文配置条目与 HawCore 自己的中文镜像配置（&lt;Root&gt;/NativeSpectator.cfg）双向同步。
/// 规则：
///   * 首次看到某个英文条目时读取它的真实值（而不是默认值）写入中文镜像；
///   * 之后全局中文配置优先：中文值与上次同步值不同则推送到模组配置，模组侧变化则拉回中文配置；
///   * 全程使用 syncing 重入保护 + 上次同步值比较，防止双向事件循环；
///   * 英文条目延迟绑定（运行后才出现的键）由每次 Tick 重新扫描发现；
///   * 只写已绑定 ConfigFile 的配置项，不写其他模组、不改原模组文件、不碰按键文件。
/// </summary>
internal sealed class NativeSpectatorSync : IDisposable
{
    private readonly HawModule module;
    private readonly object gate = new();
    private readonly Dictionary<string, Slot> slots = new(StringComparer.OrdinalIgnoreCase);

    private ConfigFile? foreign;
    private bool syncing;
    private bool active;
    private bool disposed;
    private bool configHooked;

    internal NativeSpectatorSync(HawModule module)
    {
        this.module = module ?? throw new ArgumentNullException(nameof(module));
    }

    internal ConfigFile? Foreign
    {
        get
        {
            lock (gate)
            {
                return foreign;
            }
        }
    }

    internal int SlotCount
    {
        get
        {
            lock (gate)
            {
                return slots.Count;
            }
        }
    }

    internal bool Active
    {
        get
        {
            lock (gate)
            {
                return active;
            }
        }
    }

    private sealed class Slot
    {
        internal Slot(NativeSpectatorMap.Spec spec, ConfigEntryBase chinese, ConfigEntryBase foreignEntry)
        {
            Spec = spec;
            Chinese = chinese;
            Foreign = foreignEntry;
        }

        internal NativeSpectatorMap.Spec Spec { get; }
        internal ConfigEntryBase Chinese { get; }
        internal ConfigEntryBase Foreign { get; }
        internal object? LastSynced { get; set; }
        internal EventHandler? ForeignHandler { get; set; }
    }

    /// <summary>连接已加载模组已绑定的 ConfigFile；首次连接或更换文件时重新扫描并同步。</summary>
    internal bool Connect(ConfigFile boundForeign)
    {
        if (boundForeign == null)
        {
            return false;
        }

        ConfigFile? previous;
        lock (gate)
        {
            if (disposed)
            {
                return false;
            }

            previous = foreign;
            if (!ReferenceEquals(previous, boundForeign) && previous != null)
            {
                DetachHandlersLocked();
                slots.Clear();
            }

            foreign = boundForeign;
        }

        HookConfig();

        if (!ReferenceEquals(previous, boundForeign))
        {
            Scan();
        }

        return true;
    }

    internal void SetActive(bool value)
    {
        bool changed;
        lock (gate)
        {
            if (disposed)
            {
                return;
            }

            changed = active != value;
            active = value;
        }

        if (!changed)
        {
            return;
        }

        if (value)
        {
            HookConfig();
            Scan();
        }
        else
        {
            lock (gate)
            {
                DetachHandlersLocked();
                foreign = null;
                slots.Clear();
            }
        }
    }

    /// <summary>低频轮询：发现延迟绑定的英文条目并同步差异（连接由外部在无连接时重试）。</summary>
    internal void Tick()
    {
        if (!IsActive() || Foreign == null)
        {
            return;
        }

        Scan();

        Slot[] snapshot;
        lock (gate)
        {
            snapshot = new Slot[slots.Count];
            slots.Values.CopyTo(snapshot, 0);
        }

        foreach (var slot in snapshot)
        {
            SyncSlot(slot);
        }
    }

    private bool IsActive()
    {
        lock (gate)
        {
            return active && !disposed;
        }
    }

    private void HookConfig()
    {
        lock (gate)
        {
            if (configHooked || disposed)
            {
                return;
            }

            configHooked = true;
        }

        module.Config.SettingChanged += OnChineseConfigChanged;
    }

    private void Scan()
    {
        ConfigFile? file = Foreign;
        if (file == null || !IsActive())
        {
            return;
        }

        Dictionary<string, ConfigEntryBase> bound;
        try
        {
            bound = SnapshotEntries(file);
        }
        catch (Exception ex)
        {
            HawSettings.ReportError($"[External] 读取 NativeSpectator 配置失败: {ex.GetType().Name}: {ex.Message}");
            return;
        }

        foreach (var spec in NativeSpectatorMap.Entries)
        {
            string id = spec.Id;
            lock (gate)
            {
                if (slots.ContainsKey(id))
                {
                    continue;
                }
            }

            try
            {
                if (!bound.TryGetValue(id, out var foreignEntry) || !KindMatches(spec.Kind, foreignEntry.SettingType))
                {
                    continue; // 英文条目尚未绑定（延迟绑定），下次 Tick 再看。
                }

                var chinese = BindChineseMirror(spec, foreignEntry);
                var slot = new Slot(spec, chinese, foreignEntry);
                slot.LastSynced = foreignEntry.BoxedValue;

                EventHandler foreignHandler = (_, _) => OnForeignChanged(id);
                Subscribe(foreignEntry, foreignHandler, true);
                slot.ForeignHandler = foreignHandler;

                lock (gate)
                {
                    if (disposed || !ReferenceEquals(foreign, file))
                    {
                        Subscribe(foreignEntry, foreignHandler, false);
                        return;
                    }

                    slots[id] = slot;
                }

                // 中文镜像已存在（上次保存的全局值）时全局优先，立即把中文值推给模组；
                // 否则把首次读到的真实值写入中文镜像。
                SyncSlotAfterBind(slot);
            }
            catch (Exception ex)
            {
                HawSettings.ReportError($"[External] 同步 {spec.Section}/{spec.Key} 失败: {ex.GetType().Name}: {ex.Message}");
            }
        }
    }

    // 绑定时不做「全局优先」比较：中文镜像若已在配置文件中（或刚从真实值绑定）则先把模组值拉平到中文；
    // 但首次绑定时中文镜像的初始值就是实时读取的真实值，因此两侧一致，不产生写入。
    private void SyncSlotAfterBind(Slot slot)
    {
        if (syncing || !IsActive())
        {
            return;
        }

        try
        {
            object? globalValue = slot.Chinese.BoxedValue;
            object? foreignValue = slot.Foreign.BoxedValue;
            if (ValuesEqual(globalValue, foreignValue))
            {
                slot.LastSynced = foreignValue;
                return;
            }

            // 中文镜像已存在且与模组真实值不同：以全局中文配置优先，推送到模组已绑定的英文条目。
            syncing = true;
            try
            {
                slot.Foreign.BoxedValue = globalValue;
                slot.Foreign.ConfigFile.Save();
                slot.LastSynced = slot.Foreign.BoxedValue;
            }
            finally
            {
                syncing = false;
            }
        }
        catch (Exception ex)
        {
            HawSettings.ReportError($"[External] 同步 {slot.Spec.Section}/{slot.Spec.Key} 失败: {ex.GetType().Name}: {ex.Message}");
        }
    }

    private static Dictionary<string, ConfigEntryBase> SnapshotEntries(ConfigFile file)
    {
        var map = new Dictionary<string, ConfigEntryBase>(StringComparer.Ordinal);
        foreach (var pair in file)
        {
            var definition = pair.Key;
            map[definition.Section + "\u0001" + definition.Key] = pair.Value;
        }

        return map;
    }

    private static bool KindMatches(NativeValueKind kind, Type? type)
    {
        if (type == null) return false;
        return kind switch
        {
            NativeValueKind.Bool => type == typeof(bool),
            NativeValueKind.Float => type == typeof(float),
            NativeValueKind.Text => type == typeof(string),
            _ => false,
        };
    }

    private ConfigEntryBase BindChineseMirror(NativeSpectatorMap.Spec spec, ConfigEntryBase foreignEntry)
    {
        object initialValue = foreignEntry.BoxedValue ?? spec.DefaultValue;
        string description = spec.ZhDescription;
        var config = module.Config;

        switch (spec.Kind)
        {
            case NativeValueKind.Bool:
                return config.Bind(spec.ZhSection, spec.ZhKey, initialValue is bool flag && flag, description);
            case NativeValueKind.Float:
                return config.Bind(spec.ZhSection, spec.ZhKey, ConvertToFloat(initialValue, (float)spec.DefaultValue), description);
            default:
                return config.Bind(spec.ZhSection, spec.ZhKey, initialValue as string ?? (string)spec.DefaultValue, description);
        }
    }

    private static float ConvertToFloat(object? value, float fallback)
    {
        try
        {
            if (value == null) return fallback;
            if (value is float single) return single;
            return Convert.ToSingle(value, System.Globalization.CultureInfo.InvariantCulture);
        }
        catch
        {
            return fallback;
        }
    }

    private static void Subscribe(ConfigEntryBase entry, EventHandler handler, bool add)
    {
        try
        {
            switch (entry)
            {
                case ConfigEntry<bool> boolEntry:
                    if (add) boolEntry.SettingChanged += handler; else boolEntry.SettingChanged -= handler;
                    break;
                case ConfigEntry<float> floatEntry:
                    if (add) floatEntry.SettingChanged += handler; else floatEntry.SettingChanged -= handler;
                    break;
                case ConfigEntry<string> textEntry:
                    if (add) textEntry.SettingChanged += handler; else textEntry.SettingChanged -= handler;
                    break;
            }
        }
        catch
        {
            // 事件订阅/退订失败不影响其余配置项。
        }
    }

    private void OnForeignChanged(string id)
    {
        if (syncing || !IsActive())
        {
            return;
        }

        Slot? slot;
        lock (gate)
        {
            if (disposed || !slots.TryGetValue(id, out slot))
            {
                return;
            }
        }

        SyncSlot(slot);
    }

    private void OnChineseConfigChanged(object? sender, SettingChangedEventArgs e)
    {
        if (syncing || !IsActive())
        {
            return;
        }

        Slot? match = null;
        lock (gate)
        {
            foreach (var slot in slots.Values)
            {
                if (ReferenceEquals(slot.Chinese, e.ChangedSetting))
                {
                    match = slot;
                    break;
                }
            }
        }

        if (match != null)
        {
            SyncSlot(match);
        }
    }

    private void SyncSlot(Slot slot)
    {
        if (syncing || !IsActive())
        {
            return;
        }

        try
        {
            object? globalValue = slot.Chinese.BoxedValue;
            object? foreignValue = slot.Foreign.BoxedValue;
            if (ValuesEqual(globalValue, foreignValue))
            {
                slot.LastSynced = foreignValue;
                return;
            }

            bool globalChanged = !ValuesEqual(globalValue, slot.LastSynced);

            syncing = true;
            try
            {
                if (globalChanged)
                {
                    // 全局优先：把中文配置的值写回模组已绑定的同名英文条目。
                    slot.Foreign.BoxedValue = globalValue;
                    slot.Foreign.ConfigFile.Save();
                    slot.LastSynced = slot.Foreign.BoxedValue;
                }
                else
                {
                    // 只有模组侧变化：拉回中文镜像并保存全局配置。
                    slot.Chinese.BoxedValue = foreignValue;
                    module.Config.Save();
                    slot.LastSynced = slot.Chinese.BoxedValue;
                }
            }
            finally
            {
                syncing = false;
            }
        }
        catch (Exception ex)
        {
            HawSettings.ReportError($"[External] 同步 {slot.Spec.Section}/{slot.Spec.Key} 失败: {ex.GetType().Name}: {ex.Message}");
        }
    }

    private static bool ValuesEqual(object? left, object? right)
    {
        if (left == null && right == null) return true;
        if (left == null || right == null) return false;
        if (left is float lf && right is float rf)
        {
            return lf.Equals(rf) || (float.IsNaN(lf) && float.IsNaN(rf));
        }

        return left.Equals(right);
    }

    private void DetachHandlersLocked()
    {
        foreach (var slot in slots.Values)
        {
            if (slot.ForeignHandler != null)
            {
                Subscribe(slot.Foreign, slot.ForeignHandler, false);
            }
        }
    }

    public void Dispose()
    {
        bool unhook;
        lock (gate)
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            active = false;
            DetachHandlersLocked();
            slots.Clear();
            foreign = null;
            unhook = configHooked;
            configHooked = false;
        }

        if (unhook)
        {
            try
            {
                module.Config.SettingChanged -= OnChineseConfigChanged;
            }
            catch
            {
                // 卸载时移除事件失败不影响其他清理。
            }
        }
    }
}
