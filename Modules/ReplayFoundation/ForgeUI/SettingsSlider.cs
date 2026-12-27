#nullable disable warnings
using System;

namespace HawReplayUI;

public sealed record SettingsSlider(string Id, string TextKey, Func<float> Get, Action<float> Set);
