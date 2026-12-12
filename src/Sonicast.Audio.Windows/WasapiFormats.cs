using System.Diagnostics;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using Sonicast.Core.Audio;
using Sonicast.Core.Endpoints;

namespace Sonicast.Audio.Windows;

/// <summary>Mapping helpers between NAudio/WASAPI types and Sonicast contract types.</summary>
internal static class WasapiFormats
{
    private static readonly Guid SubTypeIeeeFloat = new("00000003-0000-0010-8000-00aa00389b71");
    private static readonly Guid SubTypePcm = new("00000001-0000-0010-8000-00aa00389b71");

    /// <summary>Maps a NAudio wave format (plain or extensible) to an <see cref="AudioFormat"/>.</summary>
    public static AudioFormat ToAudioFormat(WaveFormat format)
    {
        var type = SampleType.Unknown;
        var mask = 0;
        if (format is WaveFormatExtensible ext)
        {
            mask = ext.ChannelMask;
            if (ext.SubFormat == SubTypeIeeeFloat)
            {
                type = SampleType.Float;
            }
            else if (ext.SubFormat == SubTypePcm)
            {
                type = SampleType.Pcm;
            }
        }
        else if (format.Encoding == WaveFormatEncoding.IeeeFloat)
        {
            type = SampleType.Float;
        }
        else if (format.Encoding == WaveFormatEncoding.Pcm)
        {
            type = SampleType.Pcm;
        }

        return new AudioFormat(format.SampleRate, format.Channels, type, format.BitsPerSample, mask);
    }

    /// <summary>
    /// Speaker mask to use when the endpoint reports none (non-extensible mix format): mono = front center,
    /// stereo = front left+right, otherwise 0 ("no specific assignment").
    /// </summary>
    public static int DefaultChannelMask(int channels) => channels switch
    {
        1 => 0x4,
        2 => 0x3,
        _ => 0,
    };

    /// <summary>Creates the Sonicast canonical wire format (float32 interleaved) as a WAVEFORMATEXTENSIBLE.</summary>
    public static WaveFormat CreateFloat32(int sampleRate, int channels, int channelMask)
    {
        var mask = channelMask != 0 ? channelMask : DefaultChannelMask(channels);
        return new WaveFormatExtensible(sampleRate, 32, channels, true, 32, mask);
    }

    /// <summary>Maps a Windows device state to the contract enum.</summary>
    public static EndpointState ToEndpointState(DeviceState state) => state switch
    {
        DeviceState.Active => EndpointState.Active,
        DeviceState.Disabled => EndpointState.Disabled,
        DeviceState.NotPresent => EndpointState.NotPresent,
        DeviceState.Unplugged => EndpointState.Unplugged,
        _ => EndpointState.Unknown,
    };

    /// <summary>
    /// Converts an IAudioClock QPC position (100-nanosecond units, per IAudioClock::GetPosition docs) to
    /// <see cref="Stopwatch"/> ticks. Splits seconds and remainder to avoid 64-bit overflow.
    /// </summary>
    public static long Qpc100nsToStopwatchTicks(ulong qpc100ns)
    {
        const ulong UnitsPerSecond = 10_000_000UL;
        var freq = (ulong)Stopwatch.Frequency;
        var seconds = qpc100ns / UnitsPerSecond;
        var remainder = qpc100ns % UnitsPerSecond;
        return (long)((seconds * freq) + (remainder * freq / UnitsPerSecond));
    }

    /// <summary>Converts 100-ns REFERENCE_TIME units to milliseconds.</summary>
    public static double HnsToMilliseconds(long hns) => hns / 10_000.0;

    /// <summary>Extracts the HRESULT of a failed Core Audio call, or <see cref="Exception.HResult"/> for other exceptions.</summary>
    public static int HResultOf(Exception ex) => ex.HResult;
}
