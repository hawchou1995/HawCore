#nullable disable warnings
using System;
using System.IO;
using System.Linq;
using BepInEx;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HawReplayAudio;
using HawReplayUI;
using HawReplayVisual;
using GTFO.API;
using HarmonyLib.Public.Patching;
using UnityEngine;

namespace HawReplayFoundation;

internal static class Plugin
{
	internal const string Id = "HawChow.NativeSpectator.Core";

	internal const string Version = "1.2.1";

	internal static ModLog Logger { get; private set; }

	internal static void Start(HawCore.HawCorePlugin host, BepInEx.Configuration.ConfigFile legacyConfig)
	{
		ManualLogSource own = host.Log;
		Settings.Adopt(Id, legacyConfig);
		bool development = (HawReplayFoundation.Log.DevelopmentInstalled = DevelopmentInstalled());
		HawReplayFoundation.Log.Developer = development || Settings.Bind(Id, "Logging", "DeveloperLogs", value: false, "Write NativeSpectator's core information and debug lines to the BepInEx log. Off: only warnings and errors. Always on while ForgeDevelopment is installed.", delegate(bool on)
		{
			HawReplayFoundation.Log.Developer = on || development;
		}).Value;
		using StartupTiming startupTiming = (HawReplayFoundation.Log.Developer ? new StartupTiming(Id, own.LogInfo) : null);
		HawReplayFoundation.Log.Sinks = delegate(string id)
		{
			ManualLogSource source = ((id == Id) ? own : BepInEx.Logging.Logger.CreateLogSource(id));
			return delegate(string message)
			{
				source.Log((id == Id && HawReplayFoundation.Log.IsSilentNotice(message)) ? LogLevel.Warning : LogLevel.Error, message);
			};
		};
		Logger = HawReplayFoundation.Log.For(Id);
		PatchManager.ResolvePatcher += Hooks.Resolve;
		SharedNativeBodies.Notice = delegate(string message)
		{
			if (HawReplayFoundation.Log.Developer)
			{
				own.LogInfo(message);
			}
		};
		string text = HookBridgeBackend.Mismatch();
		if (text != null)
		{
			Logger.ErrorOnce("core-hook-bridge-mismatch", text);
		}
		Store.Root = Path.Combine(Paths.BepInExRootPath, "NativeSpectator", "Store");
		FileHashes.CacheFile = Path.Combine(Paths.CachePath, "NativeSpectator", "file-sha256.txt");
		AppDomain.CurrentDomain.ProcessExit += delegate
		{
			Store.Flush();
		};
		Net.Node = new NetNode(new GtfoTransport(), Id)
		{
			Clock = () => Time.time
		};
		Net.Notice = delegate(string message)
		{
			if (HawReplayFoundation.Log.Developer)
			{
				own.LogInfo(message);
			}
		};
		OwnHits.Open();
		LevelAPI.OnBuildStart += delegate
		{
			Net.Node.NoteWorld(NetWorldReason.Build);
		};
		Patches.CheckTargets();
		IL2CPPChainloader.Instance.Finished += Hooks.CheckAll;
		HoldPoint.NeedShutHook = delegate
		{
			Patches.Ensure("HoldPoint.Shut", typeof(HoldPointShutHook));
		};
		LevelAPI.OnBuildDone += Level.ReadDimensions;
		LevelAPI.OnLevelCleanup += delegate
		{
			Level.SetDimensions(0uL);
			StackedVolumes.Clear();
			HoldPoint.ForgetAll();
			InputLease.ReleaseAll();
			CameraLease.ReleaseAll();
			Enemies.Clear();
			SpecialSlot.Local.Clear();
			Gear.ForgetToolSlotSentries();
		};
		EventAPI.OnCheckpointReached += SpecialSlotHooks.CheckpointReached;
		EventAPI.OnCheckpointReloaded += SpecialSlotHooks.CheckpointReloaded;
		try
		{
			ItemSpawnHook.Start();
		}
		catch (Exception ex)
		{
			Logger.Error("core-items-spawned-hook", "The Items.Spawned hook could not be put on; handlers of Items.Spawned will not run: " + ex);
		}
		ReplicationMisses.Start(delegate(string message)
		{
			own.LogInfo(message);
		});
		BorkenCells.Start();
		GameEventSources.Start();
		try
		{
			StartPlayingCatchUp.Install(delegate(string message)
			{
				own.LogInfo(message);
			});
		}
		catch (Exception ex2)
		{
			Logger.Error("start-playing-hook-failed", "Late clients cannot recover an early StartPlaying: " + ex2);
		}
		Frame.Stamp();
		startupTiming?.Mark("ui");
		HawReplayUI.Plugin.Notice = delegate(string message)
		{
			if (HawReplayFoundation.Log.Developer)
			{
				own.LogInfo(message);
			}
		};
		HawReplayUI.Plugin.Load();
		startupTiming?.Mark("audio");
		HawReplayAudio.Plugin.Load();
		startupTiming?.Mark("visual");
		HawReplayVisual.Plugin.Notice = delegate(string message)
		{
			if (HawReplayFoundation.Log.Developer)
			{
				own.LogInfo(message);
			}
		};
		HawReplayVisual.Plugin.Load();
		host.AddReplayFoundationDriver();
		startupTiming?.Complete();
	}


	private static bool DevelopmentInstalled()
	{
		try
		{
			return Directory.EnumerateFiles(Paths.PluginPath, "ForgeDevelopment.Native.dll", SearchOption.AllDirectories).Any();
		}
		catch (Exception ex) when (((ex is IOException || ex is UnauthorizedAccessException) ? 1 : 0) != 0)
		{
			return false;
		}
	}
}
