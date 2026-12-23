using System;
using System.Collections.Generic;
using System.IO;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;

namespace HawChow.EquipmentTimers.Audio;

// The ONLY production file that touches UnityEngine.AudioSource / AudioClip: a custom WAV is decoded
// from disk (no web-request API, no network, no SNet packet) and played as a local 2D one-shot. Game
// voices and Wwise events never come through here - they use the game's own audio channels.
internal static class ReadySoundPlayer
{
    private const int MaxCachedClips = ClipRetentionPolicy.MaxCachedClips;
    private const int MaxWarnedFiles = 24;

    private sealed class CachedClip
    {
        public long Length;
        public long WriteTicks;
        public AudioClip Clip;
    }

    private static readonly Dictionary<string, CachedClip> Cache =
        new Dictionary<string, CachedClip>(StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<string> Warned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    // Clips that left the cache. They are retired with a deadline instead of being Destroyed while a
    // one-shot may still be playing (see ClipRetentionPolicy).
    private sealed class RetiredClip
    {
        public AudioClip Clip;
        public float RetireAt;
    }

    private static readonly List<RetiredClip> Retired = new List<RetiredClip>();

    private static GameObject _host;
    private static AudioSource _source;
    private static string _audioRoot;

    internal static string AudioRoot
    {
        get { return _audioRoot; }
    }

    internal static void Initialize(string pluginDirectory)
    {
        _audioRoot = ReadySoundPaths.AudioRoot(pluginDirectory);
    }

    // One warn line per distinct file / failure, so a broken config cannot fill the bounded log.
    internal static bool ShouldWarn(string key)
    {
        if (string.IsNullOrEmpty(key))
            return false;
        if (Warned.Count >= MaxWarnedFiles)
            return false;
        return Warned.Add(key);
    }

    // Plugin unload: the process is going away, so every clip (cached or retired) can be released now.
    internal static void Shutdown()
    {
        try
        {
            if (_host != null)
                UnityEngine.Object.Destroy(_host);
        }
        catch { }
        _host = null;
        _source = null;
        foreach (CachedClip cached in Cache.Values)
        {
            try { if (cached != null && cached.Clip != null) UnityEngine.Object.Destroy(cached.Clip); } catch { }
        }
        foreach (RetiredClip retired in Retired)
        {
            try { if (retired != null && retired.Clip != null) UnityEngine.Object.Destroy(retired.Clip); } catch { }
        }
        Cache.Clear();
        Retired.Clear();
        Warned.Clear();
    }

    // Moves a clip out of the live cache instead of destroying it: it stays alive until its own length plus
    // a margin has passed AND the source is no longer playing anything.
    private static void Retire(AudioClip clip)
    {
        if (clip == null)
            return;
        float length;
        try { length = clip.length; } catch { length = 0f; }
        Retired.Add(new RetiredClip { Clip = clip, RetireAt = ClipRetentionPolicy.RetireAt(UnityEngine.Time.unscaledTime, length) });
    }

    // Called before every new load: releases the retired clips whose deadline passed.
    private static void ProcessRetired()
    {
        if (Retired.Count == 0)
            return;
        float now = UnityEngine.Time.unscaledTime;
        bool playing;
        try { playing = _source != null && _source.isPlaying; } catch { playing = true; }
        for (int i = Retired.Count - 1; i >= 0; i--)
        {
            RetiredClip retired = Retired[i];
            if (retired == null)
            {
                Retired.RemoveAt(i);
                continue;
            }
            if (!ClipRetentionPolicy.ShouldDestroy(now, retired.RetireAt, playing))
                continue;
            try { if (retired.Clip != null) UnityEngine.Object.Destroy(retired.Clip); } catch { }
            Retired.RemoveAt(i);
        }
    }

    private static void EvictToCapacity()
    {
        while (ClipRetentionPolicy.IsOverCapacity(Cache.Count, ClipRetentionPolicy.MaxCachedClips) && Cache.Count > 0)
        {
            string oldestKey = null;
            long oldestStamp = long.MaxValue;
            foreach (KeyValuePair<string, CachedClip> pair in Cache)
            {
                if (pair.Value == null)
                {
                    oldestKey = pair.Key;
                    break;
                }
                if (pair.Value.WriteTicks < oldestStamp)
                {
                    oldestStamp = pair.Value.WriteTicks;
                    oldestKey = pair.Key;
                }
            }
            if (oldestKey == null)
                break;
            CachedClip evicted = Cache[oldestKey];
            Cache.Remove(oldestKey);
            if (evicted != null)
                Retire(evicted.Clip);
        }
    }

    // Plays one custom WAV. False means "nothing was played" and the caller falls back to the native
    // event; the reason is only used for the one-time warning.
    internal static bool TryPlay(string relativeFile, float volume, out string reason)
    {
                reason = null;
        ProcessRetired();
        string fullPath;
        if (!ReadySoundPaths.TryResolve(_audioRoot, relativeFile, out fullPath, out reason))
            return false;

        AudioClip clip;
        if (!TryLoadClip(fullPath, out clip, out reason))
            return false;

        AudioSource source = EnsureSource();
        if (source == null)
        {
            reason = "the audio source could not be created";
            return false;
        }

        try
        {
            float scale = volume < 0f ? 0f : (volume > 1f ? 1f : volume);
            source.PlayOneShot(clip, scale);
            return true;
        }
        catch (Exception failure)
        {
            reason = failure.GetType().Name + ": " + failure.Message;
            return false;
        }
    }

    private static AudioSource EnsureSource()
    {
        if (_source != null)
            return _source;
        try
        {
            _host = new GameObject("EquipmentTimersAudio");
            _host.hideFlags = HideFlags.HideAndDontSave;
            UnityEngine.Object.DontDestroyOnLoad(_host);
            _source = _host.AddComponent<AudioSource>();
            if (_source == null)
                return null;
            _source.playOnAwake = false;
            _source.loop = false;
            _source.spatialBlend = 0f;
            _source.volume = 1f;
            _source.mute = false;
            return _source;
        }
        catch
        {
            _source = null;
            return null;
        }
    }

    // Reads and decodes the file, keeping one clip per path. The cached clip is reused while the file
    // length and write time are unchanged, so a replaced WAV is picked up on the next completion.
    private static bool TryLoadClip(string fullPath, out AudioClip clip, out string reason)
    {
        clip = null;
        reason = null;

        FileInfo info;
        try
        {
            info = new FileInfo(fullPath);
            if (!info.Exists)
            {
                reason = "the file does not exist";
                return false;
            }
        }
        catch (Exception failure)
        {
            reason = failure.GetType().Name + ": " + failure.Message;
            return false;
        }

        if (Cache.TryGetValue(fullPath, out CachedClip cached) && cached != null && cached.Clip != null
            && cached.Length == info.Length && cached.WriteTicks == info.LastWriteTimeUtc.Ticks)
        {
            clip = cached.Clip;
            return true;
        }

        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(fullPath);
        }
        catch (Exception failure)
        {
            reason = failure.GetType().Name + ": " + failure.Message;
            return false;
        }

        WavClip decoded;
        if (!WavDecoder.TryDecode(bytes, out decoded, out reason))
            return false;

        try
        {
            AudioClip created = AudioClip.Create(info.Name, decoded.Frames, decoded.Channels, decoded.SampleRate, false);
            if (created == null)
            {
                reason = "Unity refused to create the audio clip";
                return false;
            }
            var samples = new Il2CppStructArray<float>(decoded.Samples);
            if (!created.SetData(samples, 0))
            {
                reason = "Unity refused the sample data";
                return false;
            }

                        EvictToCapacity();
            Cache[fullPath] = new CachedClip { Length = info.Length, WriteTicks = info.LastWriteTimeUtc.Ticks, Clip = created };
            clip = created;
            return true;
        }
        catch (Exception failure)
        {
            reason = failure.GetType().Name + ": " + failure.Message;
            return false;
        }
    }
}
