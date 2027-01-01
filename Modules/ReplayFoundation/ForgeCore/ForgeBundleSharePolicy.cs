using System;
using System.Collections.Generic;

namespace HawReplayFoundation;

internal enum ForgeBundleOwnerState { Absent, Verified, Unverified }
internal enum ForgeBundleRoute { Local, Borrow, Refuse }
internal readonly record struct ForgeBundleIdentity(string Resource, long Length, string Sha256, bool IsFile = false);

/// <summary>Only version-audited built-in bundles may cross the optional ForgeCore cache boundary.</summary>
internal static class ForgeBundleSharePolicy
{
    internal const string OwnerGuid = "NAinfini.ForgeCore";
    internal const string OwnerDllSha256 = "E5461363234C4AE32AA51734B8E3F208507D2FC0308FD646A8E8643EB9994035";
    internal static readonly Guid OwnerMvid = new("2a4d05a0-93d2-4502-89d2-ebfafa0b7940");
    private const string Owner123DllSha256 = "4448F50FF119B403F11F6E852CCF818E5A06B64977762C083328CEEE3C7F8138";
    private static readonly Guid Owner123Mvid = new("6b79edba-7280-47de-a20d-5be99f7a9306");
    private static readonly Version Owner122Version = new(1, 2, 2, 0);
    private static readonly Version Owner123Version = new(1, 2, 3, 0);
    internal const string OurMod = "HawChow.NativeSpectator.Core";
    internal const string FontFile = "ForgeUI-fonts.bundle";
    internal static readonly ForgeBundleIdentity Font = new(FontFile, 5333780, "348430828F92CB1FA1DDE10CCD6C7677E5F1B03F6B0D706A0F3712B3C5AA4DF3", true);

    internal static ForgeBundleIdentity? Embedded(string mod, string key) => mod != OurMod ? null : key switch
    {
        "forgevisual-shaders" => new("ForgeCore.Shaders.forgevisual-shaders.shaderbundle", 941643, "6A27490EEDAA63D5D02D758F004EF3BCE7A798DE9F55F79BE4A39C0C2BE7E4AC"),
        "forge-vfx.bundle" => new("ForgeVisual.Vfx.forge-vfx.bundle", 859631, "373F87CBFAE94EF4DC473B75C956BF0C2394C1E498095F4319261732DE0BEF52"),
        "forgevisual-zone-shader" => new("ForgeCore.Shaders.forgevisual-zone-shader.shaderbundle", 5399, "4B11C31564D46AE243C75CE547894C9D620683DFAC6926809E00975EEBB09DBB"),
        "HawReplayUI.PowerOn" => new("ForgeCore.Shaders.forgeui-power-on.shaderbundle", 59212, "9E6AAB3A9EB98571DC1DFD8277CF1F67626803F62D72E947F85985090D196806"),
        "HawReplayUI.ScreenEffects" => new("ForgeCore.Shaders.forgeui-screen-effects.shaderbundle", 79201, "35BF3C0454B40B04D44502311CFCC74ADB2C0D90D416E183184F8D229E7CDA7C"),
        _ => null
    };

    internal static bool Exact(ForgeBundleIdentity expected, long bytes, string? hash)
        => bytes == expected.Length && string.Equals(hash, expected.Sha256, StringComparison.OrdinalIgnoreCase);
    // A version is eligible for prewarming only. Borrowing also requires the matching
    // assembly fingerprint, public API, owner continuity and an exact resource match.
    internal static bool SupportedOwner(string version) => version is "1.2.2" or "1.2.3";

    internal static bool OwnerIdentity(string guid, Version? version, Guid mvid, string? dllHash)
        => guid == OwnerGuid &&
           ((version == Owner122Version && mvid == OwnerMvid &&
             string.Equals(dllHash, OwnerDllSha256, StringComparison.OrdinalIgnoreCase)) ||
            (version == Owner123Version && mvid == Owner123Mvid &&
             string.Equals(dllHash, Owner123DllSha256, StringComparison.OrdinalIgnoreCase)));

    internal static ForgeBundleRoute Route(ForgeBundleIdentity? known, ForgeBundleOwnerState state, long bytes, string? hash, bool externalResourceVerified)
    {
        if (!known.HasValue || state == ForgeBundleOwnerState.Absent) return ForgeBundleRoute.Local;
        return state == ForgeBundleOwnerState.Verified && externalResourceVerified && Exact(known.Value, bytes, hash)
            ? ForgeBundleRoute.Borrow : ForgeBundleRoute.Refuse;
    }

    // After a verified broker attempt, repeating it is unsafe if the native asset disappeared or the old
    // broker failed. The local Assets cache serves live successful references; no automatic re-load.
    internal static ForgeBundleRoute ExecuteOnce<T>(ForgeBundleIdentity known, HashSet<ForgeBundleIdentity> attempted,
        ForgeBundleRoute route, Func<T?> acquire, Func<T,bool> alive, out T? result) where T:class
    {
        result=null;
        if(route!=ForgeBundleRoute.Borrow)return route;
        if(!attempted.Add(known))return ForgeBundleRoute.Refuse;
        return Execute(route,acquire,alive,out result);
    }

    // A borrow has exactly one broker attempt. Failure returns no asset; caller cannot fall through to native load.
    internal static ForgeBundleRoute Execute<T>(ForgeBundleRoute route, Func<T?> acquire, Func<T,bool> alive, out T? result) where T:class
    {
        result = null;
        if (route != ForgeBundleRoute.Borrow) return route;
        try { var candidate = acquire(); if (candidate != null && alive(candidate)) { result = candidate; return ForgeBundleRoute.Borrow; } }
        catch { }
        return ForgeBundleRoute.Refuse;
    }
}


/// <summary>Process lifetime continuity: once verified, a disappeared/replaced owner must never be
/// treated as new, even if its original instance later reappears. Unity may still own prior bundles.</summary>
internal sealed class ForgeBundleOwnerContinuity
{
    private object? verified, candidate;
    private bool seenRegistration, lost;
    internal ForgeBundleOwnerState Observe(bool registered, object? instance, bool assemblyLoaded)
    {
        if (lost) return ForgeBundleOwnerState.Unverified;
        if (!registered)
        {
            candidate = null;
            seenRegistration |= assemblyLoaded;
            if (verified != null) lost = true;
            return seenRegistration || assemblyLoaded || lost ? ForgeBundleOwnerState.Unverified : ForgeBundleOwnerState.Absent;
        }
        seenRegistration = true; candidate = instance;
        if (verified != null)
        {
            if (!ReferenceEquals(verified, instance)) { lost = true; return ForgeBundleOwnerState.Unverified; }
            return ForgeBundleOwnerState.Verified;
        }
        return ForgeBundleOwnerState.Unverified; // includes registered but Instance not set yet
    }
    internal ForgeBundleOwnerState Unknown(){if(verified!=null)lost=true;candidate=null;return ForgeBundleOwnerState.Unverified;}
    internal bool MayVerify(object? instance) => !lost && instance != null && ReferenceEquals(candidate,instance) &&
        (verified == null || ReferenceEquals(verified,instance));
    internal bool Confirm(object instance)
    {
        if (!MayVerify(instance)) return false;
        verified = instance; return true;
    }
}

