#nullable disable warnings
using System;
using System.Collections.Generic;
using System.Reflection;

namespace HawReplayFoundation;

internal static class HookOwners
{
	internal const string OwnPrefix = "HawChow.NativeSpectator.Core.Hooks/";

	internal const string ObservePrefix = "HawChow.NativeSpectator.Core.Observe/";

	private static readonly Dictionary<MethodBase, (string Owner, string Set)> Owned = new Dictionary<MethodBase, (string, string)>();

	internal static string? Claim(string owner, MethodBase target, string set)
	{
		if (Owned.TryGetValue(target, out (string, string) value))
		{
			if (!(value.Item1 != owner))
			{
				if (!(value.Item2 == set))
				{
					return "native-hook-declaration-changed";
				}
				return "";
			}
			return "native-hook-writer-conflict existing=" + value.Item1;
		}
		Owned.Add(target, (owner, set));
		return null;
	}

	internal static string? Refusal(string owner, MethodBase target)
	{
		if (!Owned.TryGetValue(target, out (string, string) value) || !(value.Item1 != owner))
		{
			return null;
		}
		return "native-hook-writer-conflict existing=" + value.Item1;
	}

	internal static void Release(string owner, MethodBase target)
	{
		if (Owned.TryGetValue(target, out (string, string) value) && value.Item1 == owner)
		{
			Owned.Remove(target);
		}
	}

	internal static string? OwnerOf(MethodBase target)
	{
		if (!Owned.TryGetValue(target, out (string, string) value))
		{
			return null;
		}
		return value.Item1;
	}

	internal static string? Package(string patchOwner, MethodInfo callback)
	{
		if (patchOwner.StartsWith(ObservePrefix, StringComparison.Ordinal))
		{
			return null;
		}
		return HawCore.ReplaySupportOwnership.IsOwn(callback.DeclaringType) ? "NativeSpectator" : null;
	}

	internal static SortedSet<string> Packages(IEnumerable<(string Owner, MethodInfo Callback)> patches)
	{
		SortedSet<string> sortedSet = new SortedSet<string>(StringComparer.Ordinal);
		foreach (var patch in patches)
		{
			string item = patch.Owner;
			MethodInfo item2 = patch.Callback;
			string text = Package(item, item2);
			if (text != null)
			{
				sortedSet.Add(text);
			}
		}
		return sortedSet;
	}

	internal static List<string> Shared(Func<MethodBase, IEnumerable<(string Owner, MethodInfo Callback)>> patches)
	{
		List<string> list = new List<string>();
		foreach (MethodBase key in Owned.Keys)
		{
			SortedSet<string> sortedSet = Packages(patches(key));
			if (sortedSet.Count > 1)
			{
				list.Add(key.DeclaringType?.FullName + "." + key.Name + ": " + string.Join(", ", sortedSet));
			}
		}
		list.Sort(StringComparer.Ordinal);
		return list;
	}
}
