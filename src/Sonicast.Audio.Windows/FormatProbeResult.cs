namespace Sonicast.Audio.Windows;

/// <summary>Outcome of probing one sample rate on one endpoint with <see cref="FormatProbe"/> (never audible).</summary>
/// <param name="SampleRate">Requested sample rate.</param>
/// <param name="Channels">Channel count of the probed float32 format (the endpoint mix channels).</param>
/// <param name="ChannelMask">Speaker mask of the probed format.</param>
/// <param name="AutoConvertInitSucceeded">Initialize with AUTOCONVERTPCM | SRC_DEFAULT_QUALITY | EVENTCALLBACK succeeded.</param>
/// <param name="AutoConvertHResult">0 on success, otherwise the failing HRESULT.</param>
/// <param name="BufferFrames">Buffer size in frames after a successful initialise; 0 otherwise.</param>
/// <param name="StreamLatencyMilliseconds">OS-reported (Estimated) stream latency after initialise, or null.</param>
/// <param name="NativeFormatSupported">IAudioClient::IsFormatSupported accepted the format without AUTOCONVERTPCM.</param>
/// <param name="NativeInitSucceeded">Initialize without AUTOCONVERTPCM (EVENTCALLBACK only) succeeded.</param>
/// <param name="NativeHResult">0 on success, otherwise the failing HRESULT of the non-converting initialise.</param>
/// <param name="Error">Open/enumeration failure text (no device identifiers), or null.</param>
public sealed record FormatProbeResult(
    int SampleRate,
    int Channels,
    int ChannelMask,
    bool AutoConvertInitSucceeded,
    int AutoConvertHResult,
    int BufferFrames,
    double? StreamLatencyMilliseconds,
    bool NativeFormatSupported,
    bool NativeInitSucceeded,
    int NativeHResult,
    string? Error);
