#nullable disable warnings
using System;

namespace HawReplayAudio;

[AttributeUsage(AttributeTargets.Class)]
internal sealed class LazyHookAttribute : Attribute
{
	internal HookGroup Group { get; }

	public LazyHookAttribute(HookGroup group)
	{
		Group = group;
	}
}
