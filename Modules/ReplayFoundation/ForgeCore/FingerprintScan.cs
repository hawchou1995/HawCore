#nullable disable warnings
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace HawReplayFoundation;

// Facts about one scene collected by FingerprintScan.TryRoots.
internal struct FingerprintSceneScan
{
	internal int Handle;

	internal bool Valid;

	internal bool Loaded;

	internal int Roots;

	internal int ActiveRoots;
}

// One scene handed to the scan planner. Token is opaque to production (Unity keeps its Scene in
// Scene); tests put their modeled scene there.
internal struct FingerprintSceneInfo
{
	internal Scene Scene;

	internal object Token;

	internal int Handle;

	internal bool Valid;

	internal bool Loaded;
}

// One component read by the fast path (or by the legacy fallback) before formatting.
internal struct FingerprintHit
{
	internal bool Alive;

	internal bool Active;

	internal HideFlags Flags;

	internal HideFlags OwnerFlags;

	internal string Name;

	internal Vector3 Position;
}

// Unity-facing boundary. Production uses UnityFingerprintWorld; the offline suite substitutes a
// modeled world so the real production planner/filter/rollback methods run without a Unity runtime.
internal interface IFingerprintWorld
{
	int SceneCount { get; }

	bool TrySceneAt(int index, out FingerprintSceneInfo scene);

	bool TryPersistentScene(out FingerprintSceneInfo scene);

	bool TryReadRoots(in FingerprintSceneInfo scene, List<object> activeRoots, out int totalRoots);

	bool TryCollect<T>(IReadOnlyList<object> roots, List<FingerprintHit> hits) where T : Component;
}

// Real Unity access. The DontDestroyOnLoad scene cannot be relied on through
// SceneManager.GetSceneByName; a single hidden inactive anchor created once gets its scene
// directly. Nothing read from the scene (roots, components) is cached across frames.
internal sealed class UnityFingerprintWorld : IFingerprintWorld
{
	private static GameObject _persistentAnchor;

	public int SceneCount => SceneManager.sceneCount;

	public bool TrySceneAt(int index, out FingerprintSceneInfo info)
	{
		info = Info(SceneManager.GetSceneAt(index));
		return true;
	}

	public bool TryPersistentScene(out FingerprintSceneInfo info)
	{
		info = default(FingerprintSceneInfo);
		try
		{
			GameObject anchor = _persistentAnchor;
			if (anchor == null)
			{
				anchor = new GameObject("HawCore fingerprint anchor");
				anchor.hideFlags = HideFlags.HideAndDontSave;
				UnityEngine.Object.DontDestroyOnLoad(anchor);
				anchor.SetActive(false);
				_persistentAnchor = anchor;
			}
			info = Info(anchor.scene);
			return info.Valid && info.Loaded;
		}
		catch
		{
			info = default(FingerprintSceneInfo);
			return false;
		}
	}

	public bool TryReadRoots(in FingerprintSceneInfo info, List<object> activeRoots, out int totalRoots)
	{
		totalRoots = 0;
		Scene scene = info.Scene;
		if (!scene.IsValid() || !scene.isLoaded)
		{
			return false;
		}
		Il2CppSystem.Collections.Generic.List<GameObject> roots = new Il2CppSystem.Collections.Generic.List<GameObject>();
		scene.GetRootGameObjects(roots);
		totalRoots = roots.Count;
		for (int i = 0; i < roots.Count; i++)
		{
			GameObject root = roots[i];
			if (root == null || !root.activeSelf)
			{
				continue;
			}
			activeRoots.Add(root);
		}
		return true;
	}

	public bool TryCollect<T>(IReadOnlyList<object> roots, List<FingerprintHit> hits) where T : Component
	{
		Il2CppSystem.Collections.Generic.List<T> found = new Il2CppSystem.Collections.Generic.List<T>();
		for (int r = 0; r < roots.Count; r++)
		{
			GameObject root = roots[r] as GameObject;
			if (root == null)
			{
				return false;
			}
			found.Clear();
			root.GetComponentsInChildren<T>(false, found);
			for (int i = 0; i < found.Count; i++)
			{
				T component = found[i];
				if (component == null)
				{
					continue;
				}
				hits.Add(FingerprintScan.HitOf(component));
			}
		}
		return true;
	}

	private static FingerprintSceneInfo Info(Scene scene)
	{
		bool valid = scene.IsValid();
		return new FingerprintSceneInfo
		{
			Scene = scene,
			Handle = scene.handle,
			Valid = valid,
			Loaded = valid && scene.isLoaded
		};
	}
}

// Level.FingerprintSteps support: replaces the six global object-table scans
// (UnityEngine.Object.FindObjectsOfType<T>) with a lookup under the active roots of every loaded
// scene plus DontDestroyOnLoad, falling back to the old global scan whenever a complete scene
// snapshot cannot be obtained. Main-thread only, like the Unity calls.
internal static class FingerprintScan
{
	internal const string PersistentSceneName = "DontDestroyOnLoad";

	internal static IFingerprintWorld World { get; set; } = new UnityFingerprintWorld();

	internal static string Cm(Vector3 v)
	{
		return Math.Round(v.x * 100f).ToString(CultureInfo.InvariantCulture) + "," + Math.Round(v.y * 100f).ToString(CultureInfo.InvariantCulture) + "," + Math.Round(v.z * 100f).ToString(CultureInfo.InvariantCulture);
	}

	internal static string Line(string label, string name, Vector3 position)
	{
		return label + "|" + name + "|" + Cm(position);
	}

	internal static List<string> Sorted(IEnumerable<string> lines)
	{
		List<string> list = lines.ToList();
		list.Sort(StringComparer.Ordinal);
		return list;
	}

	// True only when every observed scene is valid, loaded and yielded a root list, at least one
	// active root exists, and duplicate handles are counted once.
	internal static bool Accept(IReadOnlyList<FingerprintSceneScan> scans)
	{
		if (scans == null || scans.Count == 0)
		{
			return false;
		}
		int num = 0;
		for (int i = 0; i < scans.Count; i++)
		{
			FingerprintSceneScan scan = scans[i];
			if (!scan.Valid || !scan.Loaded || scan.Roots < 0)
			{
				return false;
			}
			bool duplicate = false;
			for (int j = 0; j < i; j++)
			{
				if (scans[j].Handle == scan.Handle)
				{
					duplicate = true;
					break;
				}
			}
			if (!duplicate)
			{
				num += scan.ActiveRoots;
			}
		}
		return num > 0;
	}

	// Unambiguous fast-path hit: alive, active and no DontSave flag on component or owner.
	internal static bool Include(in FingerprintHit hit)
	{
		return hit.Alive && hit.Active && (hit.Flags & HideFlags.DontSave) == 0 && (hit.OwnerFlags & HideFlags.DontSave) == 0;
	}

	// Live, active hit carrying DontSave flags: FindObjectsOfType<T>() hide-flag semantics cannot
	// be proven from managed code, so the fast path never guesses (drop or keep). TryDescribe
	// rolls back and the caller runs the unchanged old native scan instead.
	internal static bool Ambiguous(in FingerprintHit hit)
	{
		return hit.Alive && hit.Active && ((hit.Flags & HideFlags.DontSave) != 0 || (hit.OwnerFlags & HideFlags.DontSave) != 0);
	}

	internal static FingerprintHit HitOf<T>(T component) where T : Component
	{
		GameObject owner = component.gameObject;
		return new FingerprintHit
		{
			Alive = true,
			Active = owner.activeInHierarchy,
			Flags = component.hideFlags,
			OwnerFlags = owner.hideFlags,
			Name = owner.name,
			Position = component.transform.position
		};
	}

	internal static bool TryRoots(out List<object> roots)
	{
		IFingerprintWorld world = World;
		roots = new List<object>();
		try
		{
			int sceneCount = world.SceneCount;
			if (sceneCount <= 0)
			{
				return false;
			}
			List<FingerprintSceneScan> scans = new List<FingerprintSceneScan>(sceneCount + 1);
			for (int i = 0; i < sceneCount; i++)
			{
				if (!world.TrySceneAt(i, out FingerprintSceneInfo scene) || !AddScene(world, scene, scans, roots))
				{
					roots.Clear();
					return false;
				}
			}
			if (!world.TryPersistentScene(out FingerprintSceneInfo persistent) || !AddScene(world, persistent, scans, roots))
			{
				roots.Clear();
				return false;
			}
			if (Accept(scans))
			{
				return true;
			}
			roots.Clear();
			return false;
		}
		catch
		{
			roots.Clear();
			return false;
		}
	}

	private static bool AddScene(IFingerprintWorld world, in FingerprintSceneInfo scene, List<FingerprintSceneScan> scans, List<object> roots)
	{
		FingerprintSceneScan scan = default(FingerprintSceneScan);
		scan.Handle = scene.Handle;
		scan.Valid = scene.Valid;
		scan.Loaded = scene.Valid && scene.Loaded;
		scan.Roots = -1;
		if (scan.Loaded)
		{
			if (HasHandle(scans, scan.Handle))
			{
				return true;
			}
			int before = roots.Count;
			if (!world.TryReadRoots(scene, roots, out int totalRoots))
			{
				return false;
			}
			scan.Roots = totalRoots;
			scan.ActiveRoots = roots.Count - before;
		}
		scans.Add(scan);
		return true;
	}

	private static bool HasHandle(List<FingerprintSceneScan> scans, int handle)
	{
		for (int i = 0; i < scans.Count; i++)
		{
			if (scans[i].Handle == handle)
			{
				return true;
			}
		}
		return false;
	}

	// Active components of T under the active roots of every loaded scene. On any failure the
	// partial lines are removed and false is returned so the caller runs the old global scan.
	internal static bool TryDescribe<T>(string label, List<string> lines) where T : Component
	{
		int count = lines.Count;
		try
		{
			IFingerprintWorld world = World;
			if (!TryRoots(out List<object> roots))
			{
				return false;
			}
			List<FingerprintHit> hits = new List<FingerprintHit>();
			if (!world.TryCollect<T>(roots, hits))
			{
				Rollback(lines, count);
				return false;
			}
			for (int i = 0; i < hits.Count; i++)
			{
				FingerprintHit hit = hits[i];
				if (Include(hit))
				{
					lines.Add(Line(label, hit.Name, hit.Position));
				}
				else if (Ambiguous(hit))
				{
					Rollback(lines, count);
					return false;
				}
			}
			return true;
		}
		catch
		{
			Rollback(lines, count);
			return false;
		}
	}

	private static void Rollback(List<string> lines, int count)
	{
		if (lines.Count > count)
		{
			lines.RemoveRange(count, lines.Count - count);
		}
	}

	// Old 1.3.30 fallback output, unchanged: FindObjectsOfType<T>() results are filtered only by
	// null and formatted from name/position, without reading hideFlags or active state, so a
	// fallback cannot throw again on a flag read that already failed the fast path.
	internal static void Append<T>(string label, Il2CppArrayBase<T> found, List<string> lines) where T : Component
	{
		if (found == null)
		{
			return;
		}
		for (int i = 0; i < found.Length; i++)
		{
			T val = found[i];
			if (!(val == null))
			{
				lines.Add(Line(label, val.gameObject.name, val.transform.position));
			}
		}
	}

	internal static GenerationFingerprint Assemble(Dictionary<string, IReadOnlyList<string>> lines, ulong combinedChecksum, uint expeditionChecksum)
	{
		Dictionary<string, string> dictionary = new Dictionary<string, string>
		{
			["native"] = new Fingerprint().Add("combined", combinedChecksum).Add("expedition", expeditionChecksum).Hex()
		};
		foreach (KeyValuePair<string, IReadOnlyList<string>> line in lines)
		{
			line.Deconstruct(out var key, out var value);
			string text = key;
			IReadOnlyList<string> readOnlyList = value;
			Fingerprint fingerprint = new Fingerprint();
			foreach (string item in readOnlyList)
			{
				fingerprint.Add(text, item);
			}
			dictionary[text] = fingerprint.Hex();
		}
		Fingerprint fingerprint2 = new Fingerprint();
		foreach (string item2 in dictionary.Keys.OrderBy<string, string>((string k) => k, StringComparer.Ordinal))
		{
			fingerprint2.Add(item2, dictionary[item2]);
		}
		return new GenerationFingerprint
		{
			Whole = fingerprint2.Hex(),
			Sections = dictionary,
			Lines = lines,
			NativeChecksum = combinedChecksum,
			ExpeditionChecksum = expeditionChecksum
		};
	}
}

// Rate-limited slow-step gate: admits only elapsed >= threshold, at most once per stage per
// cooldown, with a fixed process-wide cap. Main-thread only.
internal sealed class FingerprintSlowGate
{
	internal const double DefaultThresholdMs = 40.0;

	internal const double DefaultCooldownMs = 10000.0;

	internal const int DefaultMaxReports = 64;

	private readonly Dictionary<string, double> _last = new Dictionary<string, double>(StringComparer.Ordinal);

	private readonly double _thresholdMs;

	private readonly double _cooldownMs;

	private readonly int _maxReports;

	internal int Reports { get; private set; }

	internal FingerprintSlowGate(double thresholdMs = DefaultThresholdMs, double cooldownMs = DefaultCooldownMs, int maxReports = DefaultMaxReports)
	{
		_thresholdMs = thresholdMs;
		_cooldownMs = cooldownMs;
		_maxReports = maxReports;
	}

	internal bool TryAdmit(string stage, double elapsedMs, double nowMs)
	{
		if (Reports >= _maxReports || !double.IsFinite(elapsedMs) || elapsedMs < _thresholdMs || !double.IsFinite(nowMs))
		{
			return false;
		}
		if (_last.TryGetValue(stage, out var last) && nowMs - last < _cooldownMs)
		{
			return false;
		}
		_last[stage] = nowMs;
		Reports++;
		return true;
	}
}

// Low-overhead per-step timing: Begin/End bracket only synchronous work before a yield, so the
// wait between MoveNext calls is never charged to a step. The fast path is two timestamp reads,
// no allocation, no logging and no Unity call; frame number and sink are read only once a report
// has been admitted.
internal static class FingerprintDiag
{
	internal static FingerprintSlowGate Gate = new FingerprintSlowGate();

	internal static Action<string> LogSink = null;

	internal static Func<int> FrameProvider = ReadFrame;

	internal static long Begin()
	{
		return Stopwatch.GetTimestamp();
	}

	internal static double ElapsedMs(long start, long end)
	{
		return (end - start) * (1000.0 / (double)Stopwatch.Frequency);
	}

	internal static void End(long start, string stage, int objects, int globalScans)
	{
		long timestamp = Stopwatch.GetTimestamp();
		double elapsed = ElapsedMs(start, timestamp);
		if (!Gate.TryAdmit(stage, elapsed, timestamp * (1000.0 / (double)Stopwatch.Frequency)))
		{
			return;
		}
		try
		{
			string text = Format(stage, objects, globalScans, elapsed, FrameProvider());
			Action<string> logSink = LogSink;
			if (logSink != null)
			{
				logSink(text);
			}
			else
			{
				HawCore.HawCorePlugin.Current?.Log.LogWarning(text);
			}
		}
		catch
		{
		}
	}

	internal static string Format(string stage, int objects, int globalScans, double elapsedMs, int frame)
	{
		return "[HAW_FINGERPRINT] frame=" + frame.ToString(CultureInfo.InvariantCulture) + " stage=" + stage + " objects=" + objects.ToString(CultureInfo.InvariantCulture) + " globalScans=" + globalScans.ToString(CultureInfo.InvariantCulture) + " ms=" + elapsedMs.ToString("F2", CultureInfo.InvariantCulture);
	}

	private static int ReadFrame()
	{
		return UnityEngine.Time.frameCount;
	}
}
