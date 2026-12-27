using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Configuration;

namespace HawCore.SettingsUI
{
    /// <summary>配置项值类型（供 UI 选择输入控件/校验提示）。</summary>
    public enum SettingsUiProfileValueKind { String, Boolean, Integer, Float, Enum, Array, Json, Other }

    /// <summary>保存后的生效时机分类，具体中文说明见条目 HotApplyHint。</summary>
    public enum SettingsUiProfileHotApply
    {
        /// <summary>已加载 ConfigFile 且已绑定 ConfigEntryBase：保存后立即更新内存并触发 SettingChanged 事件；监听该事件的模组即时生效，仅在启动时读取的模组仍需重启。</summary>
        ImmediateEvent,
        /// <summary>文件已加载但键未绑定：仅写入磁盘文件，需模组重载或重启游戏生效。</summary>
        UnboundDiskOnly,
        /// <summary>未加载配置：仅写入磁盘文件，不触发热生效，需重启游戏或由模组自行重读。</summary>
        UnloadedDiskOnly,
    }

    /// <summary>保存结果状态码。Success 对 Saved 与 NoChanges 均为 true。</summary>
    public enum SettingsUiProfileSaveStatus { Saved, NoChanges, ValidationFailed, Conflict, UnsafePath, Failed }

    /// <summary>搜索字段范围位掩码，可多选或取 All。</summary>
    [Flags]
    public enum SettingsUiProfileSearchScope
    {
        None = 0,
        Plugin = 1,
        File = 2,
        Section = 4,
        Key = 8,
        Value = 16,
        Description = 32,
        All = Plugin | File | Section | Key | Value | Description,
    }

    /// <summary>配置项复合键（Section + Key，精确序数匹配，可直接作 Dictionary 键）。</summary>
    public readonly record struct SettingsUiProfileEntryKey(string Section, string Key);

    /// <summary>单个配置项 UI 模型。编辑字符串/JSON 时传入纯文本值（不要自行包外层双引号），后端按 BepInEx 原生格式序列化。</summary>
    public sealed class SettingsUiProfileEntryModel
    {
        public string FileName { get; set; } = "";
        public string Section { get; set; } = "";
        public string Key { get; set; } = "";
        public SettingsUiProfileValueKind ValueKind { get; set; }
        /// <summary>去转义后的当前可读值（string 为原始字符串/JSON 原文，bool 为 true/false 小写）。</summary>
        public string DisplayValue { get; set; } = "";
        /// <summary>磁盘行内原始序列化文本。</summary>
        public string RawValue { get; set; } = "";
        public string DefaultDisplay { get; set; } = "";
        /// <summary>配置项说明（来自 ConfigDescription.Description），可参与 Description 范围搜索。</summary>
        public string Description { get; set; } = "";
        public string TypeName { get; set; } = "";
        /// <summary>候选值列表（AcceptableValues 或枚举成员名），无候选时为空列表。</summary>
        public IReadOnlyList<string> Options { get; set; } = Array.Empty<string>();
        /// <summary>所在文件是否有已加载 ConfigFile。</summary>
        public bool IsLoaded { get; set; }
        /// <summary>是否绑定到运行中的 ConfigEntryBase（修改后走内存热更新路径）。</summary>
        public bool IsBound { get; set; }
        /// <summary>字符串值且内容为合法 JSON 对象/数组：编辑保存时强制 JSON 语法校验。</summary>
        public bool IsJson { get; set; }
        public bool IsJsonDocument { get; set; }
        public bool IsReadOnly { get; set; }
        public SettingsUiProfileHotApply HotApply { get; set; }
        public string HotApplyHint { get; set; } = "";
        public SettingsUiProfileEntryKey EntryKey => new(Section, Key);
    }

    /// <summary>Section 分组模型（保持文件内原始出现顺序）。</summary>
    public sealed class SettingsUiProfileSectionModel
    {
        public string Name { get; set; } = "";
        public IReadOnlyList<SettingsUiProfileEntryModel> Entries { get; set; } = Array.Empty<SettingsUiProfileEntryModel>();
    }

    /// <summary>配置文件模型。Version 为加载时磁盘字节 SHA256，保存时必须原样传回以做外部修改冲突检测。</summary>
    public sealed class SettingsUiProfileFileModel
    {
        public string FileName { get; set; } = "";
        public string PluginName { get; set; } = "";
        public string FullPath { get; set; } = "";
        public string Version { get; set; } = "";
        public bool IsLoaded { get; set; }
        public bool IsJsonDocument { get; set; }
        public bool IsReadOnly { get; set; }
        public string HotApplySummary { get; set; } = "";
        public IReadOnlyList<SettingsUiProfileSectionModel> Sections { get; set; } = Array.Empty<SettingsUiProfileSectionModel>();
        public IEnumerable<SettingsUiProfileEntryModel> AllEntries => Sections.SelectMany(s => s.Entries);
        public SettingsUiProfileEntryModel? Find(string section, string key) =>
            AllEntries.FirstOrDefault(e => string.Equals(e.Section, section, StringComparison.Ordinal) && string.Equals(e.Key, key, StringComparison.Ordinal));
    }

    /// <summary>单项编辑校验结果。Validation 失败时不会改动任何文件或内存。</summary>
    public sealed class SettingsUiProfileValidationResult
    {
        public bool IsValid { get; set; }
        public string Error { get; set; } = "";
        public string CanonicalToml { get; set; } = "";
        public string DisplayValue { get; set; } = "";
        public object? ConvertedValue { get; set; }
        public bool ForceJson { get; set; }
    }

    /// <summary>批量保存结果。失败（ValidationFailed/Conflict/UnsafePath/Failed）均保证目标文件与内存回滚到保存前状态。</summary>
    public sealed class SettingsUiProfileSaveResult
    {
        public SettingsUiProfileSaveStatus Status { get; set; }
        public bool Success => Status == SettingsUiProfileSaveStatus.Saved || Status == SettingsUiProfileSaveStatus.NoChanges;
        public string Message { get; set; } = "";
        /// <summary>备份文件绝对路径（位于 ConfigRoot/HawCoreBackups/... 下，仅在修改了已存在文件时生成）。</summary>
        public string? BackupPath { get; set; }
        /// <summary>保存成功后的最新文件 SHA256（可立即更新 UI 持有的 file.Version 继续编辑）。</summary>
        public string? NewVersion { get; set; }
        /// <summary>本次保存的热生效汇总说明，可直接展示给玩家。</summary>
        public string HotApplySummary { get; set; } = "";
        public IReadOnlyList<string> ValidationErrors { get; set; } = Array.Empty<string>();
    }
}
