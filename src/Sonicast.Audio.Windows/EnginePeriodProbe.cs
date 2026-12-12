using NAudio.CoreAudioApi;
using NAudio.Wave;
using Sonicast.Core.Audio;

namespace Sonicast.Audio.Windows;

/// <summary>
/// Non-audible shared-mode engine-period probe for the <c>diagnose</c> command. For one endpoint it reads the
/// IAudioClient3 engine period range for the current mix format and compares the buffer and stream latency reported
/// by the regular initialisation path (25 ms requested buffer, AUTOCONVERTPCM) with the low-latency path
/// (InitializeSharedAudioStream at the smallest supported period). No client is ever started. A shared-mode client
/// that is initialised can change the engine period of the whole endpoint for as long as it is open, which can
/// affect other applications on that endpoint, and a later request can be refused while the period is locked; the probe
/// disposes every client before returning and never changes a Windows setting.
/// <para>
/// API: IAudioClient3::GetSharedModeEnginePeriod and IAudioClient3::InitializeSharedAudioStream (Windows 10 1607+),
/// <see href="https://learn.microsoft.com/windows/win32/api/audioclient/nn-audioclient-iaudioclient3"/>.
/// </para>
/// </summary>
public static class EnginePeriodProbe
{
    private const long RegularBufferHns = 250_000;

    /// <summary>
    /// Safety floor for the low-latency period. Very small periods (a few hundred frames or fewer) leave the render
    /// thread under 3 ms to wake, mix and write; without a measured stability result on the target device the
    /// request stays at or above this value. The engine's own minimum is still honoured when it is larger.
    /// </summary>
    public const double SafetyFloorMilliseconds = 3.0;

    /// <summary>
    /// Smallest legal engine period (a multiple of the fundamental period within [min, max]) that is not below the
    /// safety floor, or null when no legal period exists or any figure is invalid.
    /// </summary>
    internal static uint? ChooseLowLatencyPeriod(uint fundamental, uint min, uint max, int sampleRate, double floorMilliseconds = SafetyFloorMilliseconds)
    {
        if (fundamental == 0 || sampleRate <= 0 || min == 0 || max < min)
        {
            return null;
        }

        var floorFrames = (ulong)Math.Ceiling(floorMilliseconds * sampleRate / 1000.0);
        var lowest = Math.Max((ulong)min, floorFrames);
        var multiples = (lowest + fundamental - 1) / fundamental;
        var period = multiples * fundamental;
        return period <= max ? (uint)period : null;
    }

    /// <summary>Probes one endpoint. Never starts a stream; device errors are reported in the result.</summary>
    public static EnginePeriodProbeResult Probe(string endpointId)
    {
        ArgumentException.ThrowIfNullOrEmpty(endpointId);
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            using var device = enumerator.GetDevice(endpointId);
            WaveFormat mix;
            AudioClientPeriodInfo? periods = null;
            string? periodError = null;
            using (var query = device.CreateAudioClient())
            {
                mix = query.MixFormat;
                if (!query.SupportsAudioClient3)
                {
                    periodError = "IAudioClient3 is not available on this endpoint";
                }
                else
                {
                    try
                    {
                        periods = query.GetSharedModeEnginePeriod(mix);
                    }
                    catch (Exception ex)
                    {
                        periodError = Describe(ex);
                    }
                }
            }

            var (regularFrames, regularLatency, regularError) = InitializeRegular(device, mix);
            var lowFrames = 0;
            double? lowLatency = null;
            uint lowPeriod = 0;
            string? lowError = null;
            if (periods is { } p)
            {
                if (ChooseLowLatencyPeriod(p.FundamentalPeriodInFrames, p.MinPeriodInFrames, p.MaxPeriodInFrames, mix.SampleRate) is { } chosen)
                {
                    lowPeriod = chosen;
                    (lowFrames, lowLatency, lowError) = InitializeLowLatency(device, mix, lowPeriod);
                }
                else
                {
                    lowError = "no legal engine period at or above the safety floor";
                }
            }

            return new EnginePeriodProbeResult(
                mix.SampleRate,
                periods?.DefaultPeriodInFrames ?? 0,
                periods?.FundamentalPeriodInFrames ?? 0,
                periods?.MinPeriodInFrames ?? 0,
                periods?.MaxPeriodInFrames ?? 0,
                periodError,
                regularFrames,
                regularLatency,
                regularError,
                lowPeriod,
                lowFrames,
                lowLatency,
                lowError);
        }
        catch (Exception ex)
        {
            return new EnginePeriodProbeResult(0, 0, 0, 0, 0, Describe(ex), 0, null, null, 0, 0, null, null);
        }
    }

    internal static double FramesToMilliseconds(uint frames, int sampleRate) =>
        sampleRate > 0 ? frames * 1000.0 / sampleRate : 0;

    private static (int Frames, double? Latency, string? Error) InitializeRegular(MMDevice device, WaveFormat mix)
    {
        try
        {
            using var client = device.CreateAudioClient();
            client.Initialize(
                AudioClientShareMode.Shared,
                AudioClientStreamFlags.AutoConvertPcm | AudioClientStreamFlags.SrcDefaultQuality | AudioClientStreamFlags.EventCallback,
                RegularBufferHns,
                0,
                mix,
                Guid.Empty);
            return (client.BufferSize, WasapiFormats.HnsToMilliseconds(client.StreamLatency), null);
        }
        catch (Exception ex)
        {
            return (0, null, Describe(ex));
        }
    }

    private static (int Frames, double? Latency, string? Error) InitializeLowLatency(MMDevice device, WaveFormat mix, uint periodFrames)
    {
        try
        {
            using var client = device.CreateAudioClient();
            client.InitializeSharedAudioStream(AudioClientStreamFlags.EventCallback, periodFrames, mix, Guid.Empty);
            return (client.BufferSize, WasapiFormats.HnsToMilliseconds(client.StreamLatency), null);
        }
        catch (Exception ex)
        {
            return (0, null, Describe(ex));
        }
    }

    private static string Describe(Exception ex) => $"{ex.GetType().Name} 0x{ex.HResult:X8}";
}

/// <summary>Result of <see cref="EnginePeriodProbe"/> for one endpoint (Measured by an Initialize-only probe).</summary>
/// <param name="MixSampleRate">Engine mix sample rate in Hz; 0 when the endpoint could not be opened.</param>
/// <param name="DefaultPeriodFrames">Default engine period in frames (0 if unavailable).</param>
/// <param name="FundamentalPeriodFrames">Fundamental engine period; every period must be a multiple of it.</param>
/// <param name="MinPeriodFrames">Smallest period the engine accepts for this format.</param>
/// <param name="MaxPeriodFrames">Largest period the engine accepts for this format.</param>
/// <param name="PeriodError">Why the period range is unavailable, or null.</param>
/// <param name="RegularBufferFrames">Buffer size of the regular initialisation (0 when it failed).</param>
/// <param name="RegularStreamLatencyMilliseconds">OS-reported stream latency of the regular path (Estimated).</param>
/// <param name="RegularError">Regular-path failure, or null.</param>
/// <param name="LowLatencyPeriodFrames">Period requested for the low-latency path (smallest valid multiple).</param>
/// <param name="LowLatencyBufferFrames">Buffer size of the low-latency initialisation (0 when it failed).</param>
/// <param name="LowLatencyStreamLatencyMilliseconds">OS-reported stream latency of the low-latency path (Estimated).</param>
/// <param name="LowLatencyError">Low-latency failure, or null; the render sink falls back silently in that case.</param>
public sealed record EnginePeriodProbeResult(
    int MixSampleRate,
    uint DefaultPeriodFrames,
    uint FundamentalPeriodFrames,
    uint MinPeriodFrames,
    uint MaxPeriodFrames,
    string? PeriodError,
    int RegularBufferFrames,
    double? RegularStreamLatencyMilliseconds,
    string? RegularError,
    uint LowLatencyPeriodFrames,
    int LowLatencyBufferFrames,
    double? LowLatencyStreamLatencyMilliseconds,
    string? LowLatencyError)
{
    /// <summary>Default engine period in milliseconds.</summary>
    public double DefaultPeriodMilliseconds => EnginePeriodProbe.FramesToMilliseconds(DefaultPeriodFrames, MixSampleRate);

    /// <summary>Fundamental engine period in milliseconds.</summary>
    public double FundamentalPeriodMilliseconds => EnginePeriodProbe.FramesToMilliseconds(FundamentalPeriodFrames, MixSampleRate);

    /// <summary>Minimum engine period in milliseconds.</summary>
    public double MinPeriodMilliseconds => EnginePeriodProbe.FramesToMilliseconds(MinPeriodFrames, MixSampleRate);

    /// <summary>Maximum engine period in milliseconds.</summary>
    public double MaxPeriodMilliseconds => EnginePeriodProbe.FramesToMilliseconds(MaxPeriodFrames, MixSampleRate);
}
