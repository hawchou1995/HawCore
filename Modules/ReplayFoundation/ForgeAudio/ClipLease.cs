#nullable disable warnings
using HawReplayFoundation;
using UnityEngine;

namespace HawReplayAudio;

internal sealed class ClipLease
{
	internal readonly string Key;

	internal readonly AudioClip Clip;

	internal readonly long CompressedBytes;

	internal readonly long DecodedBytes;

	internal int References;

	internal ClipLease(string key, AudioClip clip, long compressed, long decoded)
	{
		Key = key;
		Clip = clip;
		CompressedBytes = compressed;
		DecodedBytes = decoded;
		HawReplayFoundation.Assets.Keep(clip);
	}
}
