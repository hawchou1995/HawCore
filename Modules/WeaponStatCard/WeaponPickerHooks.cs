using System.Reflection;
using System.Security.Cryptography;
using BepInEx;
using BepInEx.Logging;
using CellMenu;
using HarmonyLib;
using Player;
using UnityEngine;
using NativeRows=Il2CppSystem.Collections.Generic.List<CellMenu.iScrollWindowContent>;

namespace HawCore.WeaponStatCard;

/// <summary>Only the verified current picker and its dispatch path. Unknown interop builds do not install hooks.</summary>
internal static class WeaponPickerHooks
{
    // MethodAddressToToken.db for the current GameAssembly C6A5C3CD…; TOA/Fusion/Gargantua/Survival share these mappings.
    private const string VerifiedDb="472566D8A3973E9EAA5C3E30AF3B1751F03120B9121F28A9CA695657CB58703B";
    private const string VerifiedGame="C6A5C3CD8CA5FE2A8C1A71A3D107663E8CBF01404820DBBDA2EA10C4BFD7BF55";
    private static readonly WeaponHookOwnership<Harmony,WeaponCardOverlay> ownership=new();
    private static WeaponCardOverlay? overlay=>ownership.Overlay;
    internal static bool IsQuarantined=>ownership.Quarantined;
    private static ManualLogSource? logger;
    private static WeaponCardOverlay.Opening? opening;
    internal static bool Install(HawCorePlugin plugin,ManualLogSource log,WeaponCardState state,WeaponCardWeights weights,string statePath,bool enabled)
    {
        if(IsQuarantined)throw new InvalidOperationException("WeaponStatCard cleanup uncertain; restart GTFO before enabling");
        if(ownership.Ready)return SetEnabled(enabled);
        if(!ownership.CanInstall)return false;
        logger=log;
        Harmony? candidate=null;WeaponCardOverlay? created=null;
        try
        {
            // Exact address-map guard avoids installing a trampoline on any shared/unreviewed native address.
            var db=Path.Combine(Paths.BepInExRootPath,"interop","MethodAddressToToken.db");
            using(var hash=SHA256.Create())using(var input=File.OpenRead(db))if(!string.Equals(Convert.ToHexString(hash.ComputeHash(input)),VerifiedDb,StringComparison.Ordinal))
                throw new InvalidOperationException("unverified native method address map");
            // A stale cache after a game update is not evidence of native address uniqueness. One streaming hash
            // on first enable only; never scan the executable in a picker frame.
            using(var hash=SHA256.Create())using(var input=File.OpenRead(Path.Combine(Paths.GameRootPath,"GameAssembly.dll")))if(!string.Equals(Convert.ToHexString(hash.ComputeHash(input)),VerifiedGame,StringComparison.Ordinal))
                throw new InvalidOperationException("unverified GTFO native binary");
            if(Harmony.HasAnyPatches("HawCore.WeaponStatCard")){ownership.Quarantine();throw new InvalidOperationException("existing unowned WeaponStatCard patches; restart GTFO");}
            candidate=new Harmony("HawCore.WeaponStatCard");ownership.Patch=candidate;
            Hook(candidate,typeof(CM_PlayerLobbyBar),nameof(CM_PlayerLobbyBar.ShowWeaponSelectionPopup),new[]{typeof(InventorySlot),typeof(Transform)},100731510,nameof(BeforeOpen),nameof(AfterOpen),nameof(OpenFinally));
            Hook(candidate,typeof(CM_ScrollWindow),nameof(CM_ScrollWindow.SetContentItems),new[]{typeof(NativeRows),typeof(float)},100732123,nameof(BeforeContent),nameof(AfterContent));
            Hook(candidate,typeof(CM_PageBase),nameof(CM_PageBase.UpdateButtonPress),Type.EmptyTypes,100728595,nameof(BeforePress));
            Hook(candidate,typeof(CM_PlayerLobbyBar),nameof(CM_PlayerLobbyBar.HidePopup),Type.EmptyTypes,100731524,null,nameof(AfterHide));
            Hook(candidate,typeof(CM_PlayerLobbyBar),nameof(CM_PlayerLobbyBar.SetPopupVisible),new[]{typeof(bool)},100731489,null,nameof(AfterPopupVisible));
            Hook(candidate,typeof(CM_PageLoadout),nameof(CM_PageLoadout.SetPageActive),new[]{typeof(bool)},100731337,null,nameof(AfterPageActive));
            // OnDisable is protected in native metadata; declared by this type and exact token/unique RVA.
            Hook(candidate,typeof(CM_PageLoadout),"OnDisable",Type.EmptyTypes,100731341,null,nameof(AfterPageDisable));
            created=plugin.AddComponent<WeaponCardOverlay>();ownership.Overlay=created;created.Initialize(log,state,weights,statePath,enabled);ownership.Commit();return true;
        }
        catch(Exception error)
        {
            opening=null;
            if(!Cleanup())throw new InvalidOperationException("WeaponStatCard install cleanup uncertain; restart GTFO before enabling",error);
            Notice("not installed: "+error.GetType().Name+" (native picker left unchanged)");return false;
        }
    }
    private static void Hook(Harmony h,Type type,string name,Type[] args,int token,string? prefix=null,string? postfix=null,string? finalizer=null)
    {
        var target=AccessTools.DeclaredMethod(type,name,args);if(target==null||target.DeclaringType!=type||target.Module.Name!="Modules-ASM.dll"||target.MetadataToken!=token||target.ReturnType!=typeof(void))
            throw new InvalidOperationException("unverified "+type.Name+"."+name);
        HarmonyMethod? Patch(string? n)=>n==null?null:new HarmonyMethod(AccessTools.DeclaredMethod(typeof(WeaponPickerHooks),n)??throw new MissingMethodException(n)){priority=Priority.High};
        if(h.Patch(target,prefix:Patch(prefix),postfix:Patch(postfix),finalizer:Patch(finalizer))==null)throw new InvalidOperationException("patch unavailable: "+name);
    }
    private static void BeforeOpen(CM_PlayerLobbyBar __instance,InventorySlot __0,out WeaponCardOverlay.Opening? __state)
    {
        __state=opening;
        try{opening=ownership.CanDispatch?overlay?.BeginOpening(__instance,__0):null;}catch{opening=null;}
    }
    private static void BeforeContent(CM_ScrollWindow __instance,ref NativeRows __0,out WeaponCardOverlay.Opening? __state)
    {
        __state=null;
        try{if(!ownership.CanDispatch)return;if(opening!=null){overlay?.PrepareIncoming(opening,__instance,ref __0);return;}__state=overlay?.BeginCategoryContent(__instance,__0);if(__state!=null)overlay?.PrepareIncoming(__state,__instance,ref __0);}catch{/* native list stays unchanged */}
    }
    private static void AfterContent(CM_ScrollWindow __instance,WeaponCardOverlay.Opening? __state)
    {
        try{if(ownership.CanDispatch&&__state!=null)overlay?.FinishOpening(__state,__state.Bar);}catch{try{overlay?.CancelPopup();}catch{}}
    }
    private static void AfterOpen(CM_PlayerLobbyBar __instance)
    {
        try{if(ownership.CanDispatch&&opening!=null)overlay?.FinishOpening(opening,__instance);}catch{try{overlay?.CancelPopup();}catch{}}
    }
    private static Exception? OpenFinally(Exception? __exception,WeaponCardOverlay.Opening? __state)
    {
        opening=__state;
        if(ownership.CanDispatch&&__exception!=null){try{overlay?.CancelPopup();}catch{}}
        return __exception;
    }
    private static bool BeforePress(CM_PageBase __instance)
    {
        if(!ownership.CanDrain)return true;
        try{return !(overlay?.ConsumePress(__instance)??false);}catch{return !(overlay?.SuppressFault(__instance)??false);}
    }
    private static void AfterHide(CM_PlayerLobbyBar __instance){try{if(ownership.CanDispatch)overlay?.CloseBar(__instance);}catch{}}
    private static void AfterPopupVisible(CM_PlayerLobbyBar __instance,bool __0){if(!__0)AfterHide(__instance);}
    private static void AfterPageActive(CM_PageLoadout __instance,bool __0){if(!__0)AfterPageDisable(__instance);}
    private static void AfterPageDisable(CM_PageLoadout __instance){try{if(ownership.CanDispatch)overlay?.ClosePage(__instance);}catch{}}
    internal static bool SetEnabled(bool enabled)
    {
        bool wasQuarantined=IsQuarantined;
        bool ok=ownership.SetEnabled(enabled,value=>overlay?.SetEnabled(value)??false,()=>overlay?.ForceDisabled());
        if(!wasQuarantined&&IsQuarantined){opening=null;Notice("disable/transition cleanup uncertain; feature disabled, restart GTFO before re-enabling");}
        return ok;
    }
    internal static bool RefreshWeights()=>ownership.Refresh(()=>overlay?.RefreshWeights()??false);
    private static bool Cleanup()
    {
        opening=null;
        bool ok=ownership.Cleanup(o=>o.Shutdown(),o=>UnityEngine.Object.Destroy(o),h=>
        {
            h.UnpatchSelf();
            if(Harmony.HasAnyPatches(h.Id))throw new InvalidOperationException("WeaponStatCard native unpatch incomplete");
        });
        if(!ok)Notice("cleanup uncertain; callbacks gated, restart GTFO before enabling");
        return ok;
    }
    internal static void Uninstall()
    {
        if(!Cleanup())throw new InvalidOperationException("WeaponStatCard cleanup uncertain; restart GTFO before enabling");
        logger=null;
    }
    private static void Notice(string message){try{logger?.LogWarning("[武器情报] "+message);}catch{}}
}
