#nullable disable warnings
using System;

namespace HawReplayUI;

[AttributeUsage(AttributeTargets.Class)]
internal sealed class PatchGroupAttribute : Attribute
{
	internal PatchGroup Group { get; }

	public PatchGroupAttribute(PatchGroup group)
	{
		Group = group;
	}
}
