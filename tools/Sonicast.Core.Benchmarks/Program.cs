using System.Diagnostics;
using System.Text.Json;
using Sonicast.Core.Audio;
using Sonicast.Core.Buffers;
using Sonicast.Core.Capture;
using Sonicast.Core.Dsp;
using Sonicast.Core.Engine;
using Sonicast.Core.Rendering;

const int SampleRate = 48000;
const int BlockFrames = 480;
const double FractionalRatio = 1.0012;
bool phase04 = args.Contains("--phase04=on") || args.Contains("--phase04=off");
bool synchronize = args.Contains("--phase04=on");
bool pacedOnly = args.Contains("--paced-only");
if (args.Contains("--limiter"))
{
    LimiterCost();
    return;
}
if (synchronize && args.Contains("--phase04=off"))
{
    throw new ArgumentException("Choose one Phase 04 synchronization mode.", nameof(args));
}

string[] positional = args.Where(arg => arg is not ("--phase04=on" or "--phase04=off" or "--paced-only")).ToArray();
if (positional.Length > 2)
{
    throw new ArgumentException("Expected [seconds] [endpoint-count] [--phase04=on|off] [--paced-only].", nameof(args));
}

int[] endpointCounts = [1, 2, 3, 5, 8, 10, 32, 64];
int seconds = positional.Length == 0 ? 3 : int.Parse(positional[0], System.Globalization.CultureInfo.InvariantCulture);
if (seconds is < 1 or > 120)
{
    throw new ArgumentOutOfRangeException(nameof(args), "Duration must be 1–120 seconds per endpoint count.");
}

if (positional.Length >= 2)
{
    int endpoint = int.Parse(positional[1], System.Globalization.CultureInfo.InvariantCulture);
    if (!endpointCounts.Contains(endpoint))
    {
        throw new ArgumentOutOfRangeException(nameof(args), "Use a count from the endpoint matrix.");
    }

    endpointCounts = [endpoint];
}

using var process = Process.GetCurrentProcess();
Console.WriteLine(JsonSerializer.Serialize(new
{
    kind = "metadata", Runtime = Environment.Version.ToString(), Environment.ProcessorCount,
    sampleRate = SampleRate, blockFrames = BlockFrames, pacedSeconds = seconds,
    triplicates = pacedOnly ? 0 : 3, computeBlocks = pacedOnly ? 0 : 8000, endpointCounts,
    phase04, synchronize, requestedFractionalRatio = phase04 ? FractionalRatio : 1
}));
if (!pacedOnly)
{
    foreach (int n in endpointCounts)
    {
        for (int trial = 1; trial <= 3; trial++)
        {
            Compute(n, trial);
        }
    }
}

foreach (int n in endpointCounts)
{
    Pace(n);
}

void Compute(int n, int trial)
{
    const int measuredBlocks = 8000;
    var ring = new BroadcastRing(2, SampleRate * 2);
    RingReader[] readers = Enumerable.Range(0, n).Select(_ => ring.CreateReader(BlockFrames * 6)).ToArray();
    var mapper = new ChannelMapper(2, 2, 3);
    var input = new float[(BlockFrames + (phase04 ? 1 : 0)) * 2];
    var source = new float[BlockFrames * 2];
    var target = new float[source.Length];
    var timestamps = new long[measuredBlocks];
    for (int i = 0; i < input.Length; i++)
    {
        input[i] = (float)Math.Sin(i * 0.09) * 0.18f;
    }

    double checksum = 0;
    double inputFrameDebt = 0;
    for (int i = 0; i < 3000; i++)
    {
        Block(i);
    }

    TimeSpan cpu = ReadCpu();
    long allocated = GC.GetAllocatedBytesForCurrentThread();
    long start = Stopwatch.GetTimestamp();
    for (int i = 0; i < measuredBlocks; i++)
    {
        long blockStart = Stopwatch.GetTimestamp();
        Block(i);
        timestamps[i] = Stopwatch.GetTimestamp() - blockStart;
    }

    TimeSpan elapsed = Stopwatch.GetElapsedTime(start);
    long alloc = GC.GetAllocatedBytesForCurrentThread() - allocated;
    double cpuMs = (ReadCpu() - cpu).TotalMilliseconds;
    Array.Sort(timestamps);
    Console.WriteLine(JsonSerializer.Serialize(new
    {
        kind = "compute", n, trial, synchronize, framesPerSecond = measuredBlocks * (double)BlockFrames * n / elapsed.TotalSeconds,
        wallMs = elapsed.TotalMilliseconds, cpuMs, managedBytes = alloc,
        p50Us = QuantileUs(timestamps, 0.50), p95Us = QuantileUs(timestamps, 0.95),
        p99Us = QuantileUs(timestamps, 0.99), fillFrames = readers[0].AvailableFrames,
        underruns = readers.Sum(r => r.UnderrunCount), overruns = readers.Sum(r => r.OverrunCount),
        droppedFrames = readers.Sum(r => r.DroppedFrames), checksum
    }));

    void Block(int i)
    {
        var inputFrames = BlockFrames;
        if (phase04)
        {
            // Both modes see the same slightly faster synthetic producer. Phase accumulation avoids
            // selecting an all-integer workload for the adaptive renderer.
            inputFrameDebt += BlockFrames * (FractionalRatio - 1);
            int extraFrames = (int)inputFrameDebt;
            inputFrameDebt -= extraFrames;
            inputFrames += extraFrames;
        }

        ring.Write(input.AsSpan(0, inputFrames * 2));
        for (int j = 0; j < readers.Length; j++)
        {
            if (synchronize)
            {
                readers[j].ReadAdaptive(source, FractionalRatio);
            }
            else
            {
                readers[j].Read(source);
            }

            mapper.Map(source, target, BlockFrames, 0.9f);
            checksum += target[(i + j) % target.Length];
        }
    }
}

void Pace(int n)
{
    var sinks = Enumerable.Range(0, n).Select(i => new PacedSink(i, seconds,
        phase04 ? (i * 233 % 1001) - 500 : 0, phase04)).ToArray();
    long startupAllocatedBefore = GC.GetAllocatedBytesForCurrentThread();
#pragma warning disable CA2000 // The engine owns and disposes its source.
    using var engine = new SonicastEngine(new ToneSource(), sinks, new EngineOptions { Synchronize = synchronize });
#pragma warning restore CA2000
    var startResult = engine.Start();
    long startupManagedBytes = GC.GetAllocatedBytesForCurrentThread() - startupAllocatedBefore;
    Thread.Sleep(500);
    var before = engine.GetSnapshot();
    var cpuBefore = ReadCpu();
    long allocBefore = GC.GetTotalAllocatedBytes(true);
    var memoryBefore = ReadMemory();
    long begin = Stopwatch.GetTimestamp();
    Thread.Sleep(TimeSpan.FromSeconds(seconds));
    TimeSpan wall = Stopwatch.GetElapsedTime(begin);
    long managedBytes = GC.GetTotalAllocatedBytes(true) - allocBefore;
    var cpuMs = (ReadCpu() - cpuBefore).TotalMilliseconds;
    var memoryAfter = ReadMemory();
    var after = engine.GetSnapshot();
    long stopStart = Stopwatch.GetTimestamp();
    var stopProblems = engine.Stop();
    double stopMs = Stopwatch.GetElapsedTime(stopStart).TotalMilliseconds;
    long[] wakeLateness = sinks.SelectMany(s => s.Lateness.Take(s.LatenessCount)).ToArray();
    Array.Sort(wakeLateness);
    long frames = after.Endpoints.Sum(s => s.FramesDelivered) - before.Endpoints.Sum(s => s.FramesDelivered);
    Console.WriteLine(JsonSerializer.Serialize(new
    {
        kind = "paced", n, synchronize, wallMs = wall.TotalMilliseconds, cpuMs, managedBytes, startupManagedBytes,
        managedLiveEstimateDelta = memoryAfter.heap - memoryBefore.heap,
        rssDelta = memoryAfter.rss - memoryBefore.rss,
        framesPerSecond = frames / wall.TotalSeconds,
        capturedFrames = after.FramesCaptured - before.FramesCaptured,
        renderedFrames = frames,
        minFillFrames = after.Endpoints.Min(s => s.RingBufferedFrames),
        maxFillFrames = after.Endpoints.Max(s => s.RingBufferedFrames),
        underruns = after.Endpoints.Sum(s => s.Underruns) - before.Endpoints.Sum(s => s.Underruns),
        overruns = after.Endpoints.Sum(s => s.Overruns) - before.Endpoints.Sum(s => s.Overruns),
        droppedFrames = after.Endpoints.Sum(s => s.DroppedFrames) - before.Endpoints.Sum(s => s.DroppedFrames),
        failedEndpoints = after.FailedEndpoints, after.SourceFault,
        minCorrectionPpm = synchronize ? after.Endpoints.Min(s => s.Synchronization?.CorrectionPpm) : null,
        maxCorrectionPpm = synchronize ? after.Endpoints.Max(s => s.Synchronization?.CorrectionPpm) : null,
        minInjectedClockPpm = sinks.Min(s => s.ClockPpm),
        maxInjectedClockPpm = sinks.Max(s => s.ClockPpm),
        wakeP99Us = wakeLateness.Length == 0 ? (double?)null : QuantileUs(wakeLateness, 0.99),
        stopMs, stopProblems = stopProblems.Count
    }));

    if (after.FailedEndpoints != 0 || after.SourceFault is not null || stopProblems.Count != 0 ||
        after.Endpoints.Count != n || sinks.Any(s => s.InvalidWrites != 0 || s.NonSilentWrites == 0))
    {
        throw new InvalidOperationException($"Synthetic session failed for {n} endpoints: {startResult}");
    }
}

// Per-endpoint output stage cost on one thread, 48 kHz stereo, 480-frame blocks: the former map + hard clamp
// path versus map + look-ahead limiter, for a signal below the ceiling (transparent path) and one 3 dB over it.
void LimiterCost()
{
    const int warmBlocks = 2_000;
    const int measuredBlocks = 20_000;
    var source = new float[BlockFrames * 2];
    var loud = new float[source.Length];
    for (int i = 0; i < source.Length; i++)
    {
        float sine = (float)Math.Sin(i / 2 * 0.0575);
        source[i] = sine * 0.5f;    // about -6 dBFS
        loud[i] = sine * 1.41f;     // about +3 dBFS
    }

    var target = new float[source.Length];
    var clampMapper = new ChannelMapper(2, 2, 3, ChannelMapper.MinusOneDbfs);
    var mapper = new ChannelMapper(2, 2, 3);
    foreach (var (name, input, limit) in new[] { ("map+clamp (before)", source, false),
        ("map+limiter below ceiling", source, true), ("map+limiter +3 dBFS", loud, true) })
    {
        var trials = new double[3];
        long allocated = 0;
        for (int trial = 0; trial < trials.Length; trial++)
        {
            var limiter = new SamplePeakLimiter(2, SampleRate, ChannelMapper.MinusOneDbfs);
            for (int i = 0; i < warmBlocks; i++)
            {
                Stage(input, limit, limiter);
            }

            long before = GC.GetAllocatedBytesForCurrentThread();
            long start = Stopwatch.GetTimestamp();
            for (int i = 0; i < measuredBlocks; i++)
            {
                Stage(input, limit, limiter);
            }

            trials[trial] = Stopwatch.GetElapsedTime(start).TotalNanoseconds / ((double)measuredBlocks * BlockFrames);
            allocated += GC.GetAllocatedBytesForCurrentThread() - before;
        }

        Array.Sort(trials);
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            kind = "limiter", stage = name, channels = 2, sampleRate = SampleRate, blockFrames = BlockFrames,
            measuredFramesPerTrial = measuredBlocks * BlockFrames, medianNsPerFrame = trials[1],
            minNsPerFrame = trials[0], maxNsPerFrame = trials[2], managedBytes = allocated,
            peak = target.Max(Math.Abs)
        }));
    }

    void Stage(float[] input, bool limit, SamplePeakLimiter limiter)
    {
        if (limit)
        {
            mapper.Map(input, target, BlockFrames, 1f);
            limiter.Process(target, BlockFrames);
        }
        else
        {
            clampMapper.Map(input, target, BlockFrames, 1f);
        }
    }
}

TimeSpan ReadCpu()
{
    process.Refresh();
    return process.TotalProcessorTime;
}

(long heap, long rss) ReadMemory()
{
    process.Refresh();
    return (GC.GetTotalMemory(forceFullCollection: false), process.WorkingSet64);
}

static double QuantileUs(long[] sorted, double quantile) =>
    sorted[(int)Math.Ceiling(sorted.Length * quantile) - 1] * (1_000_000d / Stopwatch.Frequency);

sealed class PacedSink(int index, int seconds, int clockPpm, bool reportTiming) : IRenderSink
{
    private const int Frames = 480;
    private readonly long _period = (long)Math.Round(Stopwatch.Frequency / (100.0 * (1 + clockPpm / 1_000_000.0)));
    private long _next;
    private long _start;
    public long[] Lateness { get; } = new long[(seconds + 2) * 100];
    public int ClockPpm { get; } = clockPpm;
    public int LatenessCount { get; private set; }
    public int NonSilentWrites { get; private set; }
    public int InvalidWrites { get; private set; }
    public string EndpointId { get; } = $"synthetic:{index}";
    public string DisplayName => EndpointId;
    public AudioFormat Format { get; private set; }
    public int BufferFrames => Frames;
    public double? StreamLatencyMilliseconds => null;
    public void Initialize(int sampleRate) => Format = AudioFormat.Float32(sampleRate, 2);
    public void Start()
    {
        _start = Stopwatch.GetTimestamp();
        _next = _start + _period;
    }

    public void Stop() { }
    public void Dispose() { }
    public bool WaitForBufferRequest(int timeoutMilliseconds)
    {
        long start = Stopwatch.GetTimestamp();
        long deadline = start + Stopwatch.Frequency * timeoutMilliseconds / 1000;
        long now = start;
        while (now < _next && now < deadline)
        {
            int remainingMs = (int)((Math.Min(_next, deadline) - now) * 1000 / Stopwatch.Frequency);
            Thread.Sleep(Math.Max(1, remainingMs));
            now = Stopwatch.GetTimestamp();
        }

        if (now < _next)
        {
            return false;
        }

        long late = now - _next;
        if (LatenessCount < Lateness.Length)
        {
            Lateness[LatenessCount++] = late;
        }

        _next = late > _period * 5 ? now + _period : _next + _period;
        return true;
    }

    public int GetWritableFrames() => Frames;
    public int GetPaddingFrames() => 0;
    public void Write(ReadOnlySpan<float> samples)
    {
        bool nonSilent = false;
        bool invalid = samples.Length > Frames * 2 || samples.Length % 2 != 0;
        foreach (float sample in samples)
        {
            nonSilent |= sample != 0f;
            invalid |= !float.IsFinite(sample) || Math.Abs(sample) > 1f;
        }

        if (nonSilent)
        {
            NonSilentWrites++;
        }

        if (invalid)
        {
            InvalidWrites++;
        }
    }
    public bool TryGetTiming(out RenderTiming timing)
    {
        if (!reportTiming)
        {
            timing = default;
            return false;
        }

        long now = Stopwatch.GetTimestamp();
        long frames = (long)((now - _start) * (Frames / (double)_period));
        timing = new RenderTiming(frames, now);
        return true;
    }
}
