using System;
using System.Reflection;
using Agents;
using HarmonyLib;
using HawChow.EquipmentTimers.Audio;
using LevelGeneration;
using UnityEngine;

namespace HawChow.EquipmentTimers.Patches;

// Two independent observations of the same moment: an alarm door was opened.
//
//   * AttemptDoorInteraction is where the replicated interaction is applied. It carries the acting Agent, which
//     this feature deliberately ignores: any opener counts. It is patched as a POSTFIX and reads the door state
//     afterwards, so a refused attempt (bad position, puzzle not startable, already in use) does not call out a
//     door that never opened.
//   * OnStateChange runs on every client when the replicated dooor status moves, and it carries the previous and
//     the new status - the only place the alarm variant of the lock can be told apart from an ordinary
//     chained-puzzle door.
//
// Both funnel into AlarmDoorCall, whose dedupe window keeps one opening to one line.
//
// They are attached explicitly instead of through PatchAll: PatchAll applies every attributed class in one call,
// so one unresolvable game signature there would take the whole mod's patches down with it. Here a failure costs
// this feature only, is reported once, and leaves the timers working. The target signatures are pinned by
// parameter type, so a future overload of either method cannot silently turn one route into an ambiguity.
internal static class AlarmDoorCallPatches
{
    // Returns null on success, or a short description of what could not be attached.
    internal static string Apply(Harmony harmony)
    {
        string interactionError = AttachDoorMethod(
            harmony,
            "AttemptDoorInteraction",
            new[] { typeof(eDoorInteractionType), typeof(float), typeof(float), typeof(Vector3), typeof(Agent) },
            "InteractionPostfix");
        string stateError = AttachDoorMethod(
            harmony,
            "OnStateChange",
            new[] { typeof(pDoorState), typeof(pDoorState), typeof(bool) },
            "StatePostfix");
        if (interactionError == null && stateError == null)
            return null;
        return (interactionError == null ? "interaction=attached" : "interaction=" + interactionError)
               + "; " + (stateError == null ? "state=attached" : "state=" + stateError);
    }

    private static string AttachDoorMethod(Harmony harmony, string methodName, Type[] signature, string patchName)
    {
        try
        {
            MethodInfo target = AccessTools.Method(typeof(LG_Door_Sync), methodName, signature);
            if (target == null)
                return "no such method";
            MethodInfo patch = AccessTools.Method(typeof(AlarmDoorCallPatches), patchName);
            if (patch == null)
                return "no such patch";
            harmony.Patch(target, postfix: new HarmonyMethod(patch));
            return null;
        }
        catch (Exception error)
        {
            return error.GetType().Name;
        }
    }

    // The door must have finished the interaction with its puzzle actually running. A prefix would report the
    // intent and could call out a door whose interaction was then refused; a postfix reporting the outcome cannot.
    private static void InteractionPostfix(LG_Door_Sync __instance, eDoorInteractionType interaction)
    {
        try
        {
            if (interaction != eDoorInteractionType.ActivateChainedPuzzle)
                return;
            if (!IsPuzzleRunning(__instance))
                return;

            AlarmDoorCall.ReportInteraction();
        }
        catch
        {
            // A read failure on either side simply means no call.
        }
    }

    private static void StatePostfix(pDoorState oldState, pDoorState newState, bool isDropinState)
    {
        try
        {
            // A mid-level drop-in seeds the current state; that is not somebody opening the door now.
            if (isDropinState)
                return;

            bool wasLockedWithAlarm = oldState.status == eDoorStatus.Closed_LockedWithChainedPuzzle_Alarm;
            bool nowPuzzleActivated = newState.status == eDoorStatus.ChainedPuzzleActivated;
            AlarmDoorCall.ReportStateChange(wasLockedWithAlarm, nowPuzzleActivated);
        }
        catch
        {
        }
    }

    private static bool IsPuzzleRunning(LG_Door_Sync door)
    {
        if (door == null)
            return false;
        pDoorState state = door.GetCurrentSyncState();
        return state.status == eDoorStatus.ChainedPuzzleActivated;
    }
}
