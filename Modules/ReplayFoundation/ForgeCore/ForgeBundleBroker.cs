using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using BepInEx.Unity.IL2CPP;
using UnityEngine;

namespace HawReplayFoundation;

/// <summary>Optional verified ForgeCore cache broker. Called on existing main-thread asset loads only.
/// No private reflection, assembly loading, foreign bundle ownership, or fallback duplicate load.</summary>
internal static class ForgeBundleBroker
{
    private static object? checkedOwner;
    private static readonly ForgeBundleOwnerContinuity continuity = new();
    private static Assembly? ownerAssembly;
    private static Func<string,string,byte[],AssetBundle?>? loadBytes;
    private static readonly Dictionary<ForgeBundleIdentity,bool> resources = new();
    private static readonly HashSet<ForgeBundleIdentity> attempted = new();

    private static bool Alive(AssetBundle bundle) => bundle != null && !bundle.WasCollected && bundle.Pointer != IntPtr.Zero;
    private static string Digest(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    private static string Digest(Stream bytes) { using var hash=SHA256.Create(); return Convert.ToHexString(hash.ComputeHash(bytes)); }
    private static bool SamePath(string a,string b) => string.Equals(Path.GetFullPath(a),Path.GetFullPath(b),StringComparison.OrdinalIgnoreCase);

    internal static bool IsOwnFontFile(string modId,string path)
    {
        if(modId!=ForgeBundleSharePolicy.OurMod)return false;
        var directory=Path.GetDirectoryName(typeof(Assets).Assembly.Location);
        return !string.IsNullOrEmpty(directory) && SamePath(path,Path.Combine(directory,"fonts",ForgeBundleSharePolicy.FontFile));
    }

    private static ForgeBundleOwnerState Owner(out object? instance)
    {
        instance=null;
        try
        {
            var plugins=IL2CPPChainloader.Instance?.Plugins;
            if(plugins==null) return continuity.Unknown();
            if(!plugins.TryGetValue(ForgeBundleSharePolicy.OwnerGuid,out var info))
            {
                // A loaded assembly without its registered owner is not proof that native bundles are gone.
                return continuity.Observe(false,null,Array.Exists(AppDomain.CurrentDomain.GetAssemblies(),a=>string.Equals(a.GetName().Name,"ForgeCore",StringComparison.Ordinal)));
            }
            instance=info.Instance;
            var observed=continuity.Observe(true,instance,true);
            if(instance==null||!continuity.MayVerify(instance))return ForgeBundleOwnerState.Unverified;
            if(ReferenceEquals(instance,checkedOwner))return observed==ForgeBundleOwnerState.Verified&&loadBytes!=null?ForgeBundleOwnerState.Verified:ForgeBundleOwnerState.Unverified;
            // Resource verification may reset for pre-verification candidates, but native load attempts are process lifetime.
            checkedOwner=instance;ownerAssembly=null;loadBytes=null;resources.Clear();
            var type=instance.GetType();var assembly=type.Assembly;
            string pluginVersion = info.Metadata.Version.ToString();
            Version? assemblyVersion = assembly.GetName().Version;
            if(type.FullName!="ForgeCore.Plugin"||assembly.GetName().Name!="ForgeCore"||info.Metadata.GUID!=ForgeBundleSharePolicy.OwnerGuid||
                !ForgeBundleSharePolicy.SupportedOwner(pluginVersion)||assemblyVersion?.ToString(3)!=pluginVersion||
                string.IsNullOrEmpty(info.Location)||string.IsNullOrEmpty(assembly.Location)||!SamePath(info.Location,assembly.Location))return ForgeBundleOwnerState.Unverified;
            string hash;using(var file=File.OpenRead(assembly.Location))hash=Digest(file);
            if(!ForgeBundleSharePolicy.OwnerIdentity(info.Metadata.GUID,assemblyVersion,assembly.ManifestModule.ModuleVersionId,hash))return ForgeBundleOwnerState.Unverified;
            var api=assembly.GetType("ForgeCore.Assets",false,false);
            var method=api?.GetMethod("LoadBytes",BindingFlags.Public|BindingFlags.Static|BindingFlags.DeclaredOnly,null,new[]{typeof(string),typeof(string),typeof(byte[])},null);
            if(api==null||!api.IsPublic||method==null||method.ReturnType!=typeof(AssetBundle)||method.IsGenericMethod)return ForgeBundleOwnerState.Unverified;
            loadBytes=(Func<string,string,byte[],AssetBundle?>)method.CreateDelegate(typeof(Func<string,string,byte[],AssetBundle?>));
            if(!continuity.Confirm(instance)){loadBytes=null;return ForgeBundleOwnerState.Unverified;}
            ownerAssembly=assembly;
            return ForgeBundleOwnerState.Verified;
        }
        catch{return continuity.Unknown();}
    }

    internal static void ReportBorrowed(string key)
    {
        try { HawCore.HawCorePlugin.Current?.Log.LogInfo("[HawCore] verified ForgeCore cache supplied borrowed bundle: " + key + "; no own native load or ownership change"); }
        catch { }
    }

    internal static bool StillOwner(object? expected)
    {
        if(expected==null)return false;
        try
        {
            var plugins=IL2CPPChainloader.Instance?.Plugins;
            if(plugins==null){continuity.Unknown();return false;}
            if(!plugins.TryGetValue(ForgeBundleSharePolicy.OwnerGuid,out var info))
            { continuity.Observe(false,null,false); return false; }
            return continuity.Observe(true,info.Instance,true)==ForgeBundleOwnerState.Verified&&ReferenceEquals(info.Instance,expected)&&ReferenceEquals(checkedOwner,expected)&&loadBytes!=null;
        }
        catch{continuity.Unknown();return false;}
    }

    // Read-only prewarm probe. True only when Owner() would certainly refuse the shared bundle: the
    // registered ForgeCore entry is visibly not the audited owner, or the ForgeCore assembly is loaded
    // without its registered owner. It never observes/confirms continuity, never touches checkedOwner,
    // ownerAssembly, loadBytes or resources, and never consumes the process-lifetime attempted tokens.
    // Unknown startup state, unreadable metadata, or matching metadata still requiring the full hash /
    // API verification return false so callers keep their original protection and landing decides.
    internal static bool OwnerCertainlyUnverified()
    {
        try
        {
            var plugins=IL2CPPChainloader.Instance?.Plugins;
            if(plugins==null)return false;
            if(!plugins.TryGetValue(ForgeBundleSharePolicy.OwnerGuid,out var info))
                return Array.Exists(AppDomain.CurrentDomain.GetAssemblies(),a=>string.Equals(a.GetName().Name,"ForgeCore",StringComparison.Ordinal));
            if(info.Instance==null)return true;
            if(info.Metadata.GUID!=ForgeBundleSharePolicy.OwnerGuid||!ForgeBundleSharePolicy.SupportedOwner(info.Metadata.Version.ToString())||string.IsNullOrEmpty(info.Location))return true;
            var type=info.Instance.GetType();var assembly=type.Assembly;
            return type.FullName!="ForgeCore.Plugin"||assembly.GetName().Name!="ForgeCore"||
                string.IsNullOrEmpty(assembly.Location)||!SamePath(info.Location,assembly.Location);
        }
        catch{return false;}
    }

    private static bool ExternalResource(ForgeBundleIdentity known)
    {
        if(resources.TryGetValue(known,out bool verified))return verified;
        try
        {
            if(ownerAssembly==null)return false;
            using Stream? stream=known.IsFile
                ? File.OpenRead(Path.Combine(Path.GetDirectoryName(ownerAssembly.Location)!,"fonts",ForgeBundleSharePolicy.FontFile))
                : ownerAssembly.GetManifestResourceStream(known.Resource);
            verified=stream!=null&&ForgeBundleSharePolicy.Exact(known,stream.Length,Digest(stream));
        }
        catch{verified=false;}
        resources[known]=verified;return verified;
    }

    internal static ForgeBundleRoute BorrowBytes(string modId,string key,ForgeBundleIdentity known,byte[] bytes,string hash,out AssetBundle? bundle,out object? owner)
    {
        var state=Owner(out owner);
        return Borrow(state,owner,modId,key,known,bytes,hash,out bundle);
    }

    internal static ForgeBundleRoute BorrowFont(string modId,string file,out AssetBundle? bundle,out object? owner,out string? hash)
    {
        bundle=null;hash=null;var state=Owner(out owner);
        if(state==ForgeBundleOwnerState.Absent)return ForgeBundleRoute.Local;
        if(state!=ForgeBundleOwnerState.Verified)return ForgeBundleRoute.Refuse;
        try
        {
            var known=ForgeBundleSharePolicy.Font;
            if(new FileInfo(file).Length!=known.Length)return ForgeBundleRoute.Refuse;
            byte[] bytes=File.ReadAllBytes(file);hash=Digest(bytes);
            return Borrow(state,owner,modId,ForgeBundleSharePolicy.FontFile,known,bytes,hash,out bundle);
        }
        catch{return ForgeBundleRoute.Refuse;}
    }

    private static ForgeBundleRoute Borrow(ForgeBundleOwnerState state,object? owner,string modId,string key,ForgeBundleIdentity known,byte[] bytes,string hash,out AssetBundle? bundle)
    {
        bool external=state==ForgeBundleOwnerState.Verified&&ExternalResource(known);
        ForgeBundleRoute route=ForgeBundleSharePolicy.Route(known,state,bytes.LongLength,hash,external);
        var broker=loadBytes;
        return ForgeBundleSharePolicy.ExecuteOnce(known,attempted,route,()=>broker!=null&&StillOwner(owner)?broker(modId,key,bytes):null,Alive,out bundle);
    }
}





