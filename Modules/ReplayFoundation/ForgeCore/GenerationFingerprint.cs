#nullable disable warnings
using System.Collections.Generic;

namespace HawReplayFoundation;

public sealed class GenerationFingerprint
{
	public string Whole { get; init; } = "";

	public IReadOnlyDictionary<string, string> Sections { get; init; } = new Dictionary<string, string>();

	public IReadOnlyDictionary<string, IReadOnlyList<string>> Lines { get; init; } = new Dictionary<string, IReadOnlyList<string>>();

	public ulong NativeChecksum { get; init; }

	public uint ExpeditionChecksum { get; init; }
}
