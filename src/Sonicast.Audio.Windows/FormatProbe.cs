using NAudio.CoreAudioApi;
using NAudio.Wave;
using Sonicast.Core.Audio;

namespace Sonicast.Audio.Windows;

/// <summary>
/// Non-audible format experiment for the <c>diagnose</c> command: for each sample rate a fresh shared-mode
/// event-driven client is initialised (never started) with float32 at the endpoint's mix channel layout, once
/// with AUTOCONVERTPCM | SRC_DEFAULT_QUALITY and once without AUTOCONVERTPCM, so that Windows' rate conversion is
/// verified rather than assumed. A failed IAudioClient::Initialize invalidates the client, hence one client per attempt.
/// </summary>
public static class FormatProbe
{
    private const long ProbeBufferHns = 250_000;

    /// <summary>Probes <paramref name="sampleRates"/> on the endpoint. Never starts a stream; never throws for device errors.</summary>
    public static IReadOnlyList<FormatProbeResult> Probe(string endpointId, IReadOnlyList<int> sampleRates)
    {
        ArgumentException.ThrowIfNullOrEmpty(endpointId);
        ArgumentNullException.ThrowIfNull(sampleRates);

        var results = new List<FormatProbeResult>(sampleRates.Count);
        foreach (var rate in sampleRates)
        {
            results.Add(ProbeOne(endpointId, rate));
        }

        return results;
    }

    private static FormatProbeResult ProbeOne(string endpointId, int rate)
    {
        int channels = 0;
        int mask = 0;
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            using var device = enumerator.GetDevice(endpointId);

            AudioFormat mix;
            using (var mixClient = device.CreateAudioClient())
            {
                mix = WasapiFormats.ToAudioFormat(mixClient.MixFormat);
            }

            var wave = WasapiFormats.CreateFloat32(rate, mix.Channels, mix.ChannelMask);
            channels = mix.Channels;
            mask = ((WaveFormatExtensible)wave).ChannelMask;

            var converted = TryInitialize(
                device,
                wave,
                AudioClientStreamFlags.AutoConvertPcm | AudioClientStreamFlags.SrcDefaultQuality | AudioClientStreamFlags.EventCallback,
                out var bufferFrames,
                out var latency);

            var supported = false;
            using (var supportClient = device.CreateAudioClient())
            {
                try
                {
                    supported = supportClient.IsFormatSupported(AudioClientShareMode.Shared, wave);
                }
                catch (Exception)
                {
                    supported = false;
                }
            }

            var native = TryInitialize(device, wave, AudioClientStreamFlags.EventCallback, out _, out _);

            return new FormatProbeResult(
                rate,
                channels,
                mask,
                converted == 0,
                converted,
                converted == 0 ? bufferFrames : 0,
                converted == 0 ? latency : null,
                supported,
                native == 0,
                native,
                null);
        }
        catch (Exception ex)
        {
            return new FormatProbeResult(rate, channels, mask, false, ex.HResult, 0, null, false, false, ex.HResult, ex.GetType().Name + ": " + ex.Message);
        }
    }

    /// <summary>Returns 0 on success, otherwise the failing HRESULT. The client is disposed without ever being started.</summary>
    private static int TryInitialize(MMDevice device, WaveFormat wave, AudioClientStreamFlags flags, out int bufferFrames, out double? latency)
    {
        bufferFrames = 0;
        latency = null;
        try
        {
            using var client = device.CreateAudioClient();
            client.Initialize(AudioClientShareMode.Shared, flags, ProbeBufferHns, 0, wave, Guid.Empty);
            bufferFrames = client.BufferSize;
            try
            {
                latency = WasapiFormats.HnsToMilliseconds(client.StreamLatency);
            }
            catch (Exception)
            {
                latency = null;
            }

            return 0;
        }
        catch (Exception ex)
        {
            return ex.HResult == 0 ? -1 : ex.HResult;
        }
    }
}
