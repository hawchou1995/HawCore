using System;

namespace HawChow.EquipmentTimers.Audio;

// A decoded PCM clip: interleaved float samples in -1..1, ready for AudioClip.SetData.
public sealed class WavClip
{
    public WavClip(int sampleRate, int channels, int frames, float[] samples)
    {
        SampleRate = sampleRate;
        Channels = channels;
        Frames = frames;
        Samples = samples;
    }

    public int SampleRate { get; }

    public int Channels { get; }

    // Frames per channel (not the length of Samples).
    public int Frames { get; }

    public float[] Samples { get; }

    public float Seconds
    {
        get { return SampleRate > 0 ? (float)Frames / SampleRate : 0f; }
    }
}

// Decoder for the only format this mod plays: a plain RIFF/WAVE file with PCM (8/16/24/32-bit) or
// IEEE float 32-bit samples, mono or stereo. Everything is bounds-checked against the real file
// length, so a truncated or hand-written header can never make the decoder read past the buffer or
// allocate a giant array. Any refusal returns null plus a short reason for the one-time warning.
public static class WavDecoder
{
    public const int MaxChannels = 2;
    public const int MaxSeconds = 30;
    public const int MinSampleRate = 8000;
    public const int MaxSampleRate = 192000;
    public const int MaxFileBytes = 32 * 1024 * 1024;

    private const ushort FormatPcm = 1;
    private const ushort FormatFloat = 3;
    private const ushort FormatExtensible = 0xFFFE;

    public static bool TryDecode(byte[] bytes, out WavClip clip, out string reason)
    {
        clip = null;
        reason = null;
        if (bytes == null || bytes.Length < 44)
        {
            reason = "file is missing or shorter than a WAV header";
            return false;
        }
        if (bytes.Length > MaxFileBytes)
        {
            reason = "file is larger than " + (MaxFileBytes / (1024 * 1024)) + " MB";
            return false;
        }
        if (!Tag(bytes, 0, "RIFF") || !Tag(bytes, 8, "WAVE"))
        {
            reason = "not a RIFF/WAVE file";
            return false;
        }

        int format = 0;
        int channels = 0;
        int sampleRate = 0;
        int bitsPerSample = 0;
        int dataOffset = -1;
        int dataLength = 0;

        int offset = 12;
        while (offset + 8 <= bytes.Length)
        {
            int chunkLength = ReadInt32(bytes, offset + 4);
            int body = offset + 8;
            if (chunkLength < 0)
            {
                reason = "chunk at offset " + offset + " declares a negative length";
                return false;
            }
            // A chunk that claims more bytes than the file holds is a broken file, not a hint.
            if (body > bytes.Length || chunkLength > bytes.Length - body)
            {
                reason = "chunk at offset " + offset + " runs past the end of the file";
                return false;
            }

            if (Tag(bytes, offset, "fmt "))
            {
                if (chunkLength < 16)
                {
                    reason = "the fmt chunk is too small";
                    return false;
                }
                format = ReadUInt16(bytes, body);
                channels = ReadUInt16(bytes, body + 2);
                sampleRate = ReadInt32(bytes, body + 4);
                bitsPerSample = ReadUInt16(bytes, body + 14);
                if (format == FormatExtensible)
                {
                    if (chunkLength < 40)
                    {
                        reason = "the WAVE_FORMAT_EXTENSIBLE fmt chunk is too small";
                        return false;
                    }
                    // The real format lives in the sub-format GUID's first two bytes.
                    format = ReadUInt16(bytes, body + 24);
                }
            }
            else if (Tag(bytes, offset, "data"))
            {
                dataOffset = body;
                dataLength = chunkLength;
            }

            // Chunks are word-aligned: an odd length is followed by one pad byte.
            int advance = chunkLength + (chunkLength & 1);
            if (advance <= 0)
            {
                reason = "a chunk declares no length";
                return false;
            }
            offset = body + advance;
        }

        if (channels <= 0 || channels > MaxChannels)
        {
            reason = channels <= 0 ? "the file declares no channels" : "only mono and stereo are supported (" + channels + " channels)";
            return false;
        }
        if (sampleRate < MinSampleRate || sampleRate > MaxSampleRate)
        {
            reason = "unsupported sample rate " + sampleRate + " Hz";
            return false;
        }
        if (bitsPerSample != 8 && bitsPerSample != 16 && bitsPerSample != 24 && bitsPerSample != 32)
        {
            reason = "unsupported bit depth " + bitsPerSample;
            return false;
        }
        if (format != FormatPcm && !(format == FormatFloat && bitsPerSample == 32))
        {
            reason = "unsupported encoding (format " + format + ", " + bitsPerSample + " bit); only PCM and 32-bit float are supported";
            return false;
        }
        if (dataOffset < 0)
        {
            reason = "the file has no data chunk";
            return false;
        }

        int bytesPerSample = bitsPerSample / 8;
        int frameBytes = bytesPerSample * channels;
        int frames = dataLength / frameBytes;
        if (frames <= 0)
        {
            reason = "the data chunk holds no complete frame";
            return false;
        }
        long maxFrames = (long)sampleRate * MaxSeconds;
        if (frames > maxFrames)
        {
            reason = "the clip is longer than " + MaxSeconds + " seconds";
            return false;
        }

        var samples = new float[frames * channels];
        bool isFloat = format == FormatFloat;
        for (int frame = 0; frame < frames; frame++)
        {
            int source = dataOffset + frame * frameBytes;
            for (int channel = 0; channel < channels; channel++)
            {
                int at = source + channel * bytesPerSample;
                samples[frame * channels + channel] = isFloat ? ReadFloat(bytes, at) : ReadPcm(bytes, at, bytesPerSample);
            }
        }

        clip = new WavClip(sampleRate, channels, frames, samples);
        return true;
    }

    private static float ReadPcm(byte[] bytes, int offset, int bytesPerSample)
    {
        switch (bytesPerSample)
        {
            case 1:
                // 8-bit PCM is unsigned with a 128 offset.
                return (bytes[offset] - 128) / 128f;
            case 2:
                return (short)(bytes[offset] | (bytes[offset + 1] << 8)) / 32768f;
            case 3:
            {
                int value = bytes[offset] | (bytes[offset + 1] << 8) | (bytes[offset + 2] << 16);
                if ((value & 0x800000) != 0)
                    value |= unchecked((int)0xFF000000);
                return value / 8388608f;
            }
            default:
            {
                int value = ReadInt32(bytes, offset);
                return (float)(value / 2147483648d);
            }
        }
    }

    private static float ReadFloat(byte[] bytes, int offset)
    {
        byte[] slice =
        {
            bytes[offset], bytes[offset + 1], bytes[offset + 2], bytes[offset + 3]
        };
        float value = BitConverter.ToSingle(slice, 0);
        if (float.IsNaN(value) || float.IsInfinity(value))
            return 0f;
        if (value > 1f)
            return 1f;
        if (value < -1f)
            return -1f;
        return value;
    }

    private static bool Tag(byte[] bytes, int offset, string tag)
    {
        if (offset < 0 || offset + tag.Length > bytes.Length)
            return false;
        for (int i = 0; i < tag.Length; i++)
        {
            if (bytes[offset + i] != (byte)tag[i])
                return false;
        }
        return true;
    }

    private static int ReadUInt16(byte[] bytes, int offset)
    {
        return bytes[offset] | (bytes[offset + 1] << 8);
    }

    private static int ReadInt32(byte[] bytes, int offset)
    {
        return bytes[offset] | (bytes[offset + 1] << 8) | (bytes[offset + 2] << 16) | (bytes[offset + 3] << 24);
    }
}
