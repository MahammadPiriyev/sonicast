using NAudio.CoreAudioApi;
using Sonicast.Core.Audio;

namespace Sonicast.Audio.Windows;

/// <summary>
/// Event-driven capture thread shared by the endpoint-loopback and process-loopback sources. Takes ownership of an
/// already-initialised (EVENTCALLBACK) <see cref="AudioClient"/>, registers the thread with MMCSS, drains packets,
/// converts to float32 into a preallocated scratch buffer and forwards to the <see cref="IFrameWriter"/>.
/// Steady-state allocations in this class: none (NAudio's capture-buffer lease is a struct; whether NAudio internals
/// allocate in GetNextPacketSize/GetBufferLease is not verified here).
/// </summary>
internal sealed class WasapiCaptureLoop : IDisposable
{
    private const int ScratchFrames = 4096;
    private const int WaitTimeoutMilliseconds = 100;
    private const int JoinTimeoutMilliseconds = 3000;

    private readonly AudioClient _client; // Owned.
    private readonly AudioCaptureClient _capture; // Owned by _client's lifetime.
    private readonly EventWaitHandle _event; // Owned.
    private readonly AudioFormat _native;
    private readonly int _blockAlign;
    private readonly float[] _scratch;
    private readonly string _threadName;
    private IFrameWriter? _writer;
    private Thread? _thread;
    private volatile bool _stop;
    private int _started;
    private int _disposed;
    private int _resourcesReleased;
    private long _frames;
    private Exception? _fault;
    private bool _threadAbandoned;

    public WasapiCaptureLoop(AudioClient initializedClient, AudioFormat nativeFormat, int blockAlign, string threadName)
    {
        _client = initializedClient;
        _native = nativeFormat;
        _blockAlign = blockAlign;
        _threadName = threadName;
        _scratch = new float[ScratchFrames * nativeFormat.Channels];
        _event = new EventWaitHandle(false, EventResetMode.AutoReset);
        try
        {
            _client.SetEventHandle(_event.SafeWaitHandle.DangerousGetHandle());
            _capture = _client.AudioCaptureClient;
        }
        catch
        {
            _event.Dispose();
            throw;
        }
    }

    public long FramesProduced => Interlocked.Read(ref _frames);

    public Exception? Fault => Volatile.Read(ref _fault);

    public void Start(IFrameWriter writer)
    {
        ArgumentNullException.ThrowIfNull(writer);
        if (writer.Channels != _native.Channels)
        {
            throw new ArgumentException($"Writer expects {writer.Channels} channels, source delivers {_native.Channels}.", nameof(writer));
        }

        if (Volatile.Read(ref _disposed) != 0)
        {
            throw new ObjectDisposedException(nameof(WasapiCaptureLoop));
        }

        if (Interlocked.Exchange(ref _started, 1) != 0)
        {
            throw new InvalidOperationException("Capture already started.");
        }

        _writer = writer;
        try
        {
            _client.Start();
            var thread = new Thread(Run) { IsBackground = true, Name = _threadName };
            thread.Start();
            _thread = thread;
        }
        catch
        {
            TryStopClient();
            throw;
        }
    }

    public void Stop()
    {
        var thread = _thread;
        if (thread is null || _threadAbandoned)
        {
            return;
        }

        _stop = true;
        try
        {
            _event.Set();
        }
        catch (ObjectDisposedException)
        {
            return;
        }

        if (!thread.Join(JoinTimeoutMilliseconds))
        {
            _threadAbandoned = true; // Never free resources a live thread may still use.
            Interlocked.CompareExchange(ref _fault, new TimeoutException("Capture thread did not stop in time."), null);
        }
        else
        {
            _thread = null;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        Stop();
        TryCompleteShutdown();
    }

    internal bool TryCompleteShutdown()
    {
        if (Volatile.Read(ref _disposed) == 0 || _thread is { } thread && !thread.Join(TimeSpan.Zero))
        {
            return false;
        }

        _thread = null;
        if (Interlocked.Exchange(ref _resourcesReleased, 1) != 0)
        {
            return true;
        }

        try
        {
            _client.Dispose();
        }
        catch (Exception)
        {
            // Teardown must not throw.
        }

        _event.Dispose();
        return true;
    }

    private void Run()
    {
        var mmcss = IntPtr.Zero;
        try
        {
            mmcss = Mmcss.TryRegister("Audio", out _);
            while (!_stop)
            {
                // Timeout instead of an infinite wait: loopback delivers no packets during silence.
                _event.WaitOne(WaitTimeoutMilliseconds);
                if (_stop)
                {
                    break;
                }

                Drain();
            }
        }
        catch (Exception ex)
        {
            Volatile.Write(ref _fault, ex);
        }
        finally
        {
            TryStopClient();
            Mmcss.Revert(mmcss);
        }
    }

    private void Drain()
    {
        var writer = _writer!;
        var channels = _native.Channels;
        while (!_stop && _capture.GetNextPacketSize() > 0)
        {
            using var lease = _capture.GetBufferLease(_blockAlign);
            var remaining = lease.FrameCount;
            var silent = (lease.Flags & AudioClientBufferFlags.Silent) != 0;
            var source = lease.Buffer;
            var offsetFrames = 0;
            while (!_stop && remaining > 0)
            {
                var chunk = Math.Min(remaining, ScratchFrames);
                var dst = _scratch.AsSpan(0, chunk * channels);
                if (silent)
                {
                    dst.Clear(); // AUDCLNT_BUFFERFLAGS_SILENT: buffer contents must be treated as zeros.
                }
                else
                {
                    SampleConverter.ToFloat(source.Slice(offsetFrames * _blockAlign, chunk * _blockAlign), chunk, _native, dst);
                }

                writer.Write(dst);
                Interlocked.Add(ref _frames, chunk);
                offsetFrames += chunk;
                remaining -= chunk;
            }
        }
    }

    private void TryStopClient()
    {
        try
        {
            _client.Stop();
        }
        catch (Exception)
        {
            // Device may already be invalidated.
        }
    }
}
