using System;
using UnityEngine;

namespace HawCore;

// Added to the BepInEx manager object by HawCorePlugin.Load; Update runs on the Unity main thread.
// Polling is throttled to one config-file scan every 0.5 s of unscaled game time so idle frames do
// no file IO. The IntPtr constructor is the IL2CPP injected-component pattern.
public sealed class HawConfigPoller : MonoBehaviour
{
    private const float PollIntervalSeconds = 0.5f;
    private float nextPollAt;

    public HawConfigPoller(IntPtr pointer) : base(pointer)
    {
    }

    private void Update()
    {
        float now = Time.unscaledTime;
        if (now < nextPollAt)
        {
            return;
        }

        nextPollAt = now + PollIntervalSeconds;
        HawSettings.Poll();
    }
}
