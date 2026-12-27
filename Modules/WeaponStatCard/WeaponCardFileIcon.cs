using System;
using System.IO;
using System.Threading.Tasks;
using UnityEngine;

namespace HawCore.WeaponStatCard;

// Last-resort PNG fallback for the hover card icon. It is only consulted when neither the native
// sprite nor GearIcons' cached sprite is usable. The game's rendered gear icon file is read on a
// background task (bounded, no Unity API) and decoded on the calling (main) thread via
// HawReplayFoundation.Images.Decode. One checksum slot; Clear releases the texture this class
// created and invalidates any in-flight read so a late completion cannot pollute a later weapon.
internal sealed class WeaponCardFileIcon
{
    private const long MaxBytes = 8L * 1024 * 1024;
    private const double RetrySeconds = 1d;

    private uint _checksum;
    private Texture2D? _texture;
    private string? _path;
    private double _nextTry;
    private int _generation;
    private Task<byte[]?>? _pending;
    private uint _pendingChecksum;
    private int _pendingGeneration;

    internal Texture2D? TryGet(uint checksum, double now)
    {
        if (checksum == 0u) return null;
        if (checksum != _checksum)
        {
            ReleaseTexture();
            _checksum = checksum;
            _path = null;
            _nextTry = 0d;
            _pending = null;
            _generation++;
        }
        if (Alive(_texture)) return _texture;
        _texture = null;
        Task<byte[]?>? pending = _pending;
        if (pending is not null)
        {
            if (!pending.IsCompleted) return null;
            _pending = null;
            if (_pendingChecksum != _checksum || _pendingGeneration != _generation) return null;
            return Apply(pending, now);
        }
        if (now < _nextTry) return null;
        string? path = _path;
        if (path is null)
        {
            path = ResolvePath(checksum);
            if (path is null)
            {
                _nextTry = now + RetrySeconds;
                return null;
            }
            _path = path;
        }
        _pendingChecksum = checksum;
        _pendingGeneration = _generation;
        try
        {
            _pending = Task.Run(() => ReadBounded(path));
        }
        catch
        {
            _pending = null;
            _nextTry = now + RetrySeconds;
        }
        return null;
    }

    // Called when the decoded texture itself fails inside GUI.DrawTexture: drop only our own
    // texture, invalidate in-flight reads and back off before rebuilding on demand.
    internal void InvalidateTexture(double now)
    {
        ReleaseTexture();
        _path = null;
        _pending = null;
        _nextTry = now + RetrySeconds;
        _generation++;
    }

    internal void Clear()
    {
        ReleaseTexture();
        _checksum = 0u;
        _path = null;
        _nextTry = 0d;
        _pending = null;
        _pendingChecksum = 0u;
        _pendingGeneration = 0;
        _generation++;
    }

    private Texture2D? Apply(Task<byte[]?> pending, double now)
    {
        if (pending.Status != TaskStatus.RanToCompletion)
        {
            _path = null;
            _nextTry = now + RetrySeconds;
            return null;
        }
        byte[]? bytes = pending.Result;
        if (bytes is null || bytes.Length == 0)
        {
            _path = null;
            _nextTry = now + RetrySeconds;
            return null;
        }
        Texture2D? texture = null;
        try
        {
            texture = HawReplayFoundation.Images.Decode(bytes, out _);
        }
        catch
        {
        }
        if (texture is not null && Alive(texture))
        {
            _texture = texture;
            _nextTry = 0d;
            return texture;
        }
        if (texture is not null) DestroyOwn(texture);
        _path = null;
        _nextTry = now + RetrySeconds;
        return null;
    }

    private void ReleaseTexture()
    {
        Texture2D? texture = _texture;
        _texture = null;
        if (texture is not null) DestroyOwn(texture);
    }

    private static void DestroyOwn(Texture2D texture)
    {
        try
        {
            if (Alive(texture)) UnityEngine.Object.Destroy(texture);
        }
        catch
        {
        }
    }

    private static bool Alive(Texture2D? texture)
    {
        if (texture is null) return false;
        try
        {
            if (texture.WasCollected || texture.Pointer == IntPtr.Zero) return false;
            return texture != null;
        }
        catch
        {
            return false;
        }
    }

    private static string? ResolvePath(uint checksum)
    {
        try
        {
            if (GearIconRendering.TryGetGearIconFilePath(checksum, out string path) && !string.IsNullOrWhiteSpace(path))
                return path.Trim();
        }
        catch
        {
        }
        return null;
    }

    private static byte[]? ReadBounded(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.SequentialScan);
            long length = stream.Length;
            if (length <= 0 || length > MaxBytes) return null;
            byte[] buffer = new byte[(int)length];
            int read = 0;
            while (read < buffer.Length)
            {
                int count = stream.Read(buffer, read, buffer.Length - read);
                if (count <= 0) return null;
                read += count;
            }
            return buffer;
        }
        catch
        {
            return null;
        }
    }
}
