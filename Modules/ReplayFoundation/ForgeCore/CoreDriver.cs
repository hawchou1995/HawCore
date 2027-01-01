#nullable disable warnings
using System;
using HawReplayAudio;
using HawReplayUI;
using HawReplayVisual;
using UnityEngine;

namespace HawReplayFoundation;

internal sealed class CoreDriver : MonoBehaviour
{
	public CoreDriver(IntPtr pointer)
		: base(pointer)
	{
	}

	private void Update()
	{
		bool landing = LandingTiming.Track(GameEventSources.State);
		using (LandingTiming.Begin(landing, "frame-stamp", method: "Frame.Stamp"))
			Frame.Stamp();
		using (LandingTiming.Begin(landing, "start-playing", method: "StartPlayingCatchUp.Update"))
			StartPlayingCatchUp.Update();
		try
		{
			using (LandingTiming.Begin(landing, "net", method: "Net.Node.Tick"))
				Net.Node.Tick(Frame.UnscaledTime);
			using (LandingTiming.Begin(landing, "solo-drop", method: "SoloDrop.Tick"))
				SoloDrop.Tick();
			using (LandingTiming.Begin(landing, "enemy-zones", method: "Enemies.TickZones"))
				Enemies.TickZones(Frame.GameTime);
			if (GameEventSources.State == eGameStateName.Generating)
				using (LandingTiming.Begin(true, "decal-prewarm", method: "HawReplayVisual.Decals.PrepareAhead"))
					HawReplayVisual.Decals.PrepareAhead();
			LandingWork.Tick();
		}
		catch (Exception error)
		{
			Failed("core", error);
		}
		try
		{
			using (LandingTiming.Begin(landing, "ui", method: "UIKitFrame.Update"))
				UIKitFrame.Update();
		}
		catch (Exception error2)
		{
			Failed("ui", error2);
		}
		try
		{
			using (LandingTiming.Begin(landing, "audio", method: "AudioDriver.Update"))
				AudioDriver.Update();
		}
		catch (Exception error3)
		{
			Failed("audio", error3);
		}
		try
		{
			using (LandingTiming.Begin(landing, "visual", method: "VisualFrame.Update"))
				VisualFrame.Update();
		}
		catch (Exception error4)
		{
			Failed("visual", error4);
		}
		using (LandingTiming.Begin(landing, "frame-callbacks", method: "Frame.Updates.Run"))
			Frame.Updates.Run(landing);
	}

	private void LateUpdate()
	{
		try
		{
			UIKitFrame.LateUpdate();
		}
		catch (Exception error)
		{
			Failed("ui late", error);
		}
		try
		{
			VisualFrame.LateUpdate();
		}
		catch (Exception error2)
		{
			Failed("visual late", error2);
		}
		Frame.LateUpdates.Run();
	}

	private void FixedUpdate()
	{
		Frame.FixedUpdates.Run();
	}

	private void OnDestroy()
	{
		try
		{
			AudioDriver.Shutdown();
		}
		catch (Exception error)
		{
			Failed("audio quit", error);
		}
		Frame.Quits.Run();
		try
		{
			Store.Flush();
		}
		catch (Exception error2)
		{
			Failed("store flush", error2);
		}
	}

	private static void Failed(string part, Exception error)
	{
		Plugin.Logger.ErrorOnce("core-frame-update-failed", "ForgeCore frame update (" + part + ") failed: " + error);
	}
}
