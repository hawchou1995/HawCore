using System;
using Il2CppInterop.Runtime.Attributes;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;

namespace HawCore.WeaponStatCard;

/// <summary>IL2CPP-safe object checks and low-cost procedural star textures for the hover card.</summary>
internal static class WeaponCardRenderGuard
{
    [HideFromIl2Cpp]
    internal static bool Alive(UnityEngine.Object? value)
    {
        if (value is null) return false;
        try { return !value.WasCollected && value.Pointer != IntPtr.Zero; }
        catch { return false; }
    }

    [HideFromIl2Cpp]
    internal static nint PointerOf(UnityEngine.Object? value)
    {
        if (value is null) return IntPtr.Zero;
        try { return value.WasCollected ? IntPtr.Zero : value.Pointer; }
        catch { return IntPtr.Zero; }
    }

    [HideFromIl2Cpp]
    internal static Font? FontOrNull(Font? font) => Alive(font) ? font : null;

    // A control is clickable only while a painted frame is still on screen (the same or previous frame).
    // The first deferred frame paints nothing, so invisible buttons can never capture a press.
    [HideFromIl2Cpp]
    internal static bool FrameInteractive(int paintedFrame, int frame)
        => paintedFrame >= 0 && frame >= paintedFrame && frame - paintedFrame <= 1;

    // Single-sample scalar rasterisation: 32*32*10 edge tests instead of 32*32*4*10 vector tests.
    [HideFromIl2Cpp]
    internal static Texture2D BuildStarTexture(bool solid)
    {
        const int size = 32;
        var px = new float[10]; var py = new float[10];
        var dx = new float[10]; var dy = new float[10];
        var slope = new float[10]; var inv = new float[10];
        for (int i = 0; i < 10; i++)
        {
            float a = Mathf.PI * .5f + i * Mathf.PI / 5f;
            float r = i % 2 == 0 ? 12.5f : 5.4f;
            px[i] = 16 + Mathf.Cos(a) * r; py[i] = 16 + Mathf.Sin(a) * r;
        }
        for (int i = 0; i < 10; i++)
        {
            int j = (i + 1) % 10;
            dx[i] = px[j] - px[i]; dy[i] = py[j] - py[i];
            slope[i] = dx[i] / dy[i];
            inv[i] = 1f / (dx[i] * dx[i] + dy[i] * dy[i]);
        }
        var pixels = new Color32[size * size];
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float fx = x + .5f, fy = y + .5f;
                bool inside = false; float best = float.PositiveInfinity;
                for (int i = 0; i < 10; i++)
                {
                    int j = (i + 1) % 10;
                    if ((py[i] > fy) != (py[j] > fy) && fx < px[i] + slope[i] * (fy - py[i])) inside = !inside;
                    float t = ((fx - px[i]) * dx[i] + (fy - py[i]) * dy[i]) * inv[i];
                    if (t < 0f) t = 0f; else if (t > 1f) t = 1f;
                    float ex = fx - (px[i] + dx[i] * t), ey = fy - (py[i] + dy[i] * t);
                    float d = ex * ex + ey * ey;
                    if (d < best) best = d;
                }
                pixels[y * size + x] = new Color32(255, 255, 255, (solid ? inside : best < 1.3225f) ? (byte)255 : (byte)0);
            }
        var texture = new Texture2D(size, size, TextureFormat.RGBA32, false);
        try
        {
            texture.name = solid ? "HawCore.WeaponCard.PinFilled" : "HawCore.WeaponCard.PinOutline";
            texture.filterMode = FilterMode.Bilinear;
            texture.wrapMode = TextureWrapMode.Clamp;
            texture.SetPixels32(new Il2CppStructArray<Color32>(pixels));
            texture.Apply(false, true);
            return texture;
        }
        catch { try { if (Alive(texture)) UnityEngine.Object.Destroy(texture); } catch { } throw; }
    }
}
