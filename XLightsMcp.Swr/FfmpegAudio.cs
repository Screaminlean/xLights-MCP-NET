// XLightsMcp.Swr: a C# port of parts of FFmpeg's libswresample (FFmpeg 9.0.2).
// libswresample  Copyright (c) 2004-2026 Michael Niedermayer and the FFmpeg developers
// C# port        Copyright (c) 2026 Screaminlean
//
// This library is free software; you can redistribute it and/or modify it under the terms of the GNU
// Lesser General Public License as published by the Free Software Foundation; either version 2.1 of the
// License, or (at your option) any later version. It is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of MERCHANTABILITY or FITNESS FOR A
// PARTICULAR PURPOSE. See COPYING.Swr.LGPL beside this library for the full licence.

namespace XLightsMcp.Swr;

/// <summary>
/// The conversion <c>ffmpeg -i file -ac 1 -ar rate -f s16le -</c> applies to decoded float audio: libswresample's
/// default downmix to mono, its resampler, then rounding to 16-bit samples.
/// </summary>
public static class FfmpegAudio
{
    /// <summary>
    /// Mono 16-bit samples at <paramref name="outRate"/> from planar float channels at <paramref name="inRate"/>.
    /// </summary>
    /// <remarks>
    /// Stereo is mixed as 0.5·left + 0.5·right: FFmpeg's default matrix puts each front channel into the centre at
    /// √½ and then, because the output is 16-bit, scales the row so its coefficients add up to 1. Each channel is
    /// resampled before the downmix: <c>swr_init</c> decides the order with <c>RSC*out_channels/in_channels - RSC &lt;
    /// out_rate/in_rate - 1</c>, where the integer division makes the left side -1, so it resamples first whenever
    /// the channel count falls. Each sample is then rounded to the
    /// nearest integer (ties to even) after scaling by 32768, and clipped, as FFmpeg's float-to-s16 conversion does.
    /// Layouts with more than two channels use FFmpeg's other matrices, which this port does not include.
    /// </remarks>
    public static short[] ToMono16(IReadOnlyList<float[]> channels, int inRate, int outRate)
    {
        ArgumentNullException.ThrowIfNull(channels);
        var resampler = new SwrResampler(inRate, outRate);
        float[] mono = channels.Count switch
        {
            1 => resampler.Process(channels[0]),
            2 => Downmix(resampler.Process(channels[0]), resampler.Process(channels[1])),
            _ => throw new NotSupportedException($"Mixing {channels.Count} channels down to mono is not supported."),
        };

        return ToInt16(mono);
    }

    /// <summary>libswresample's <c>sum2_float</c> with both coefficients 0.5.</summary>
    public static float[] Downmix(ReadOnlySpan<float> left, ReadOnlySpan<float> right)
    {
        if (left.Length != right.Length)
        {
            throw new ArgumentException("The channels have different lengths.", nameof(right));
        }

        var mono = new float[left.Length];
        for (int i = 0; i < mono.Length; i++)
        {
            float a = 0.5f * left[i], b = 0.5f * right[i];
            mono[i] = a + b;
        }

        return mono;
    }

    /// <summary>FFmpeg's float-to-s16 conversion: <c>av_clip_int16(lrintf(x * 32768))</c>.</summary>
    public static short[] ToInt16(ReadOnlySpan<float> samples)
    {
        var result = new short[samples.Length];
        for (int i = 0; i < samples.Length; i++)
        {
            float v = MathF.Round(samples[i] * 32768f, MidpointRounding.ToEven);
            result[i] = v >= 32767f ? short.MaxValue : v <= -32768f ? short.MinValue : (short)v;
        }

        return result;
    }
}
