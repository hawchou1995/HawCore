#nullable disable warnings
using System;
using System.Collections.Generic;

namespace HawReplayUI;

public sealed record SettingsChoice(UIText Title, IReadOnlyList<UIText> Options, Func<int> Get, Action<int> Set, Func<bool>? Enabled = null, Func<UIText?>? Hint = null) : SettingsRow();
