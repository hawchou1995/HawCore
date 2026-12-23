using System;
using HarmonyLib;
using HawChow.EquipmentTimers.Ui;
using SNetwork;

namespace HawChow.EquipmentTimers.Patches;

internal static class StationRecallPatches
{
    // An unavailable signature should not break the original timers' PatchAll.
    internal static void Apply(Harmony harmony)
    {
        var start = AccessTools.Method(typeof(SNet_Capture), nameof(SNet_Capture.OnBufferCommand), new[] { typeof(pBufferCommand) });
        var end = AccessTools.Method(typeof(SNet_SyncManager), nameof(SNet_SyncManager.OnRecallDone), new[] { typeof(eBufferType) });
        if (start == null || end == null) throw new MissingMethodException("GTFO checkpoint hooks");
        harmony.Patch(start, prefix: new HarmonyMethod(typeof(StationRecallPatches), nameof(BeforeCommand)));
        harmony.Patch(end, postfix: new HarmonyMethod(typeof(StationRecallPatches), nameof(AfterRecall)));
    }

    private static void BeforeCommand(pBufferCommand __0)
    {
        if (__0.operation == eBufferOperationType.RecallGameState
            || (__0.type == eBufferType.Checkpoint && __0.operation == eBufferOperationType.StartReceive))
            StationOverlay.InvalidateForRecall();
    }

    private static void AfterRecall(eBufferType __0)
    {
        if (__0 == eBufferType.Checkpoint) StationOverlay.InvalidateForRecall();
    }
}
