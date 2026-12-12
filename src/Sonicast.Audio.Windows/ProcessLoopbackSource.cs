using System.Runtime.Versioning;
using System.Text;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using Sonicast.Core.Audio;

namespace Sonicast.Audio.Windows;

/// <summary>
/// Process loopback in PROCESS_LOOPBACK_MODE_EXCLUDE_TARGET_PROCESS_TREE with Sonicast's own PID as the target:
/// captures everything rendered by other processes (documented scope; whether that spans all endpoints is
/// experiment X-1 / E-CAP-1) and never Sonicast's own output, so recursion is impossible by construction (rule R2).
/// <para>
/// API: NAudio 3.3.0 <c>AudioClient.ActivateProcessLoopbackAsync(uint, ProcessLoopbackMode)</c>, which wraps
/// ActivateAudioInterfaceAsync(VIRTUAL_AUDIO_DEVICE_PROCESS_LOOPBACK, IID_IAudioClient, AUDIOCLIENT_ACTIVATION_PARAMS).
/// Activation completes asynchronously on an MTA worker thread (the completion handler must be agile), so it is
/// started from the thread pool and awaited synchronously, which is safe regardless of the caller's apartment or
/// synchronization context. Minimum OS: Windows build 20348 (Learn); NAudio guards at 19041.
/// </para>
/// <para>
/// Format: process-loopback clients have no usable GetMixFormat, so float32 / 48000 Hz / stereo is requested
/// (D-016) with AUTOCONVERTPCM; fallbacks (PCM16 48000, PCM16 44100) are tried in order and the accepted one is
/// recorded in <see cref="AcceptedFormat"/>; the delivered <see cref="Format"/> is always float32.
/// </para>
/// <para>Silence: behaviour during silence is unverified (E-CAP-2); <see cref="IAudioSource.FramesProduced"/> may stay constant.</para>
/// </summary>
public sealed class ProcessLoopbackSource : IAudioSource
{
    private const int TargetSampleRate = 48000;
    private const int TargetChannels = 2;
    private const int StereoMask = 0x3;

    private WasapiCaptureLoop? _loop;
    private bool _disposed;

    /// <inheritdoc />
    public string Description => $"Process loopback EXCLUDE own process tree (PID {Environment.ProcessId})";

    /// <inheritdoc />
    public AudioFormat Format { get; private set; }

    /// <summary>The format Windows accepted for the capture stream (may be PCM16 if float32 was rejected).</summary>
    public AudioFormat AcceptedFormat { get; private set; }

    /// <inheritdoc />
    public long FramesProduced => _loop?.FramesProduced ?? 0;

    /// <inheritdoc />
    public Exception? Fault => _loop?.Fault;

    /// <summary>
    /// Rule R2 guard: only (own PID, EXCLUDE) is acceptable. Internal so tests can assert it.
    /// </summary>
    internal static void ValidateTarget(uint targetProcessId, ProcessLoopbackMode mode)
    {
        if (targetProcessId != (uint)Environment.ProcessId)
        {
            throw new InvalidOperationException("Process loopback must target Sonicast's own process ID (rule R2).");
        }

        if (mode != ProcessLoopbackMode.ExcludeTargetProcessTree)
        {
            throw new InvalidOperationException("Process loopback must use EXCLUDE_TARGET_PROCESS_TREE (rule R2).");
        }
    }

    /// <inheritdoc />
    public void Initialize()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!WindowsAudioBackend.IsProcessLoopbackSupported)
        {
            throw new PlatformNotSupportedException($"Process loopback requires Windows 10.0.{WindowsAudioBackend.ProcessLoopbackMinimumBuild} or later.");
        }

        if (_loop is not null)
        {
            throw new InvalidOperationException("Source is already initialized.");
        }

        var pid = (uint)Environment.ProcessId;
        const ProcessLoopbackMode mode = ProcessLoopbackMode.ExcludeTargetProcessTree;
        ValidateTarget(pid, mode);

        var failures = new StringBuilder();
        foreach (var candidate in Candidates())
        {
            AudioClient? client = null;
            try
            {
                client = ActivateBlocking(pid, mode);
                client.Initialize(
                    AudioClientShareMode.Shared,
                    AudioClientStreamFlags.Loopback | AudioClientStreamFlags.EventCallback | AudioClientStreamFlags.AutoConvertPcm | AudioClientStreamFlags.SrcDefaultQuality,
                    0,
                    0,
                    candidate,
                    Guid.Empty);

                var accepted = WasapiFormats.ToAudioFormat(candidate);
                if (!SampleConverter.IsSupported(accepted))
                {
                    throw new NotSupportedException("Candidate cannot be converted.");
                }

                _loop = new WasapiCaptureLoop(client, accepted, candidate.BlockAlign, "Sonicast.ProcessLoopback");
                AcceptedFormat = accepted;
                Format = AudioFormat.Float32(accepted.SampleRate, accepted.Channels) with { ChannelMask = accepted.ChannelMask };
                client = null;
                return;
            }
            catch (TimeoutException ex)
            {
                // Activation itself hangs: other formats would hang the same way (review L-C).
                throw new InvalidOperationException("Process loopback activation timed out: " + ex.Message, ex);
            }
            catch (Exception ex)
            {
                failures.Append(DescribeFailure(ex, candidate)).Append("; ");
            }
            finally
            {
                client?.Dispose();
            }
        }

        throw new InvalidOperationException("Process loopback activation failed for all candidate formats: " + failures);
    }

    /// <inheritdoc />
    public void Start(IFrameWriter writer)
    {
        var loop = _loop ?? throw new InvalidOperationException("Source is not initialized.");
        loop.Start(writer);
    }

    /// <inheritdoc />
    public void Stop() => _loop?.Stop();

    /// <inheritdoc />
    public bool TryCompleteShutdown() => _loop?.TryCompleteShutdown() ?? true;

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _loop?.Dispose();
    }

    /// <summary>Upper bound for asynchronous activation; it normally completes in milliseconds.</summary>
    private static readonly TimeSpan ActivationTimeout = TimeSpan.FromSeconds(5);

    // NAudio annotates this API as windows10.0.19041; the caller has already enforced the stricter 20348 guard.
    [SupportedOSPlatform("windows10.0.19041.0")]
    internal static AudioClient ActivateBlocking(uint pid, ProcessLoopbackMode mode)
    {
        var task = Task.Run(() => AudioClient.ActivateProcessLoopbackAsync(pid, mode));
        bool completed;
        try
        {
            completed = task.Wait(ActivationTimeout);
        }
        catch (AggregateException ex) when (ex.InnerExceptions.Count == 1)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerExceptions[0]).Throw();
            throw; // unreachable
        }

        if (!completed)
        {
            // Never block the control thread forever (review L3/L-C). If activation completes later, release the
            // client; if it faults later, observe the exception so it is not left unobserved.
            _ = task.ContinueWith(
                static t =>
                {
                    if (t.IsCompletedSuccessfully)
                    {
                        t.Result.Dispose();
                    }
                    else
                    {
                        _ = t.Exception;
                    }
                },
                CancellationToken.None,
                TaskContinuationOptions.None,
                TaskScheduler.Default);
            throw new TimeoutException($"Process-loopback activation did not complete within {ActivationTimeout.TotalSeconds:0} s.");
        }

        return task.Result;
    }

    internal static IEnumerable<WaveFormat> Candidates()
    {
        yield return WasapiFormats.CreateFloat32(TargetSampleRate, TargetChannels, StereoMask);
        yield return new WaveFormatExtensible(48000, 16, 2, false, 16, StereoMask);
        yield return new WaveFormatExtensible(44100, 16, 2, false, 16, StereoMask);
    }

    internal static string DescribeFailure(Exception ex, WaveFormat format) =>
        $"{format.SampleRate} Hz/{format.BitsPerSample}-bit: {ex.GetType().Name} 0x{ex.HResult:X8}";
}
