using System.Text;
using NAudio.CoreAudioApi;
using Sonicast.Core.Audio;

namespace Sonicast.Audio.Windows;

/// <summary>
/// Process loopback in PROCESS_LOOPBACK_MODE_INCLUDE_TARGET_PROCESS_TREE for one application: captures only the
/// audio rendered by the target process and its child processes. Activation uses the same documented path as
/// <see cref="ProcessLoopbackSource"/> (ActivateAudioInterfaceAsync with AUDIOCLIENT_PROCESS_LOOPBACK_PARAMS), see
/// <see href="https://learn.microsoft.com/windows/win32/coreaudio/audioclient-activation-params"/>.
/// <para>
/// Feedback guard: Sonicast's own process and any ancestor of it (whose tree would contain Sonicast) are refused.
/// This is a building block for Managed Mode (the application's own endpoint output still plays natively unless the
/// application is routed elsewhere by the user).
/// </para>
/// </summary>
public sealed class ApplicationLoopbackSource : IAudioSource
{
    private readonly uint _processId;
    private WasapiCaptureLoop? _loop;
    private bool _disposed;

    /// <summary>Creates an unopened source for the process tree rooted at <paramref name="processId"/>.</summary>
    public ApplicationLoopbackSource(uint processId)
    {
        ValidateTarget(processId);
        _processId = processId;
    }

    /// <inheritdoc />
    public string Description => $"Application loopback INCLUDE process tree (PID {_processId})";

    /// <inheritdoc />
    public AudioFormat Format { get; private set; }

    /// <summary>The format Windows accepted for the capture stream.</summary>
    public AudioFormat AcceptedFormat { get; private set; }

    /// <inheritdoc />
    public long FramesProduced => _loop?.FramesProduced ?? 0;

    /// <inheritdoc />
    public Exception? Fault => _loop?.Fault;

    /// <summary>Rejects PID 0, Sonicast itself, and ancestors of Sonicast. Internal so tests can assert it.</summary>
    internal static void ValidateTarget(uint processId)
    {
        if (processId == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(processId), "A process ID is required.");
        }

        if (ProcessTree.IsSelfOrAncestor(processId))
        {
            throw new InvalidOperationException("Application loopback must not capture Sonicast's own process tree (rule R2).");
        }
    }

    /// <inheritdoc />
    public void Initialize()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!WindowsAudioBackend.IsProcessLoopbackSupported)
        {
            throw new PlatformNotSupportedException($"Application loopback requires Windows 10.0.{WindowsAudioBackend.ProcessLoopbackMinimumBuild} or later.");
        }

        if (_loop is not null)
        {
            throw new InvalidOperationException("Source is already initialized.");
        }

        ValidateTarget(_processId);
        var failures = new StringBuilder();
        foreach (var candidate in ProcessLoopbackSource.Candidates())
        {
            AudioClient? client = null;
            try
            {
                client = ProcessLoopbackSource.ActivateBlocking(_processId, ProcessLoopbackMode.IncludeTargetProcessTree);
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

                _loop = new WasapiCaptureLoop(client, accepted, candidate.BlockAlign, "Sonicast.ApplicationLoopback");
                AcceptedFormat = accepted;
                Format = AudioFormat.Float32(accepted.SampleRate, accepted.Channels) with { ChannelMask = accepted.ChannelMask };
                client = null;
                return;
            }
            catch (TimeoutException ex)
            {
                throw new InvalidOperationException("Application loopback activation timed out: " + ex.Message, ex);
            }
            catch (Exception ex)
            {
                failures.Append(ProcessLoopbackSource.DescribeFailure(ex, candidate)).Append("; ");
            }
            finally
            {
                client?.Dispose();
            }
        }

        throw new InvalidOperationException("Application loopback activation failed for all candidate formats: " + failures);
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
}
