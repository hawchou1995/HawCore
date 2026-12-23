using System;

namespace HawChow.StackProMax;

internal static class ConfigReloadPolicy
{
	internal const int DebounceMilliseconds = 400;

	internal static bool ShouldReload(string appliedHash, string diskHash, long lastWriteUtcTicks, long nowUtcTicks, int debounceMilliseconds = 400)
	{
		if (string.IsNullOrEmpty(diskHash) || string.Equals(appliedHash, diskHash, StringComparison.Ordinal))
		{
			return false;
		}
		if (lastWriteUtcTicks <= 0 || nowUtcTicks < lastWriteUtcTicks || debounceMilliseconds < 0)
		{
			return false;
		}
		long ticks = TimeSpan.FromMilliseconds(debounceMilliseconds).Ticks;
		return nowUtcTicks - lastWriteUtcTicks >= ticks;
	}
}
