using System.Diagnostics;
using System.Text.Json;
using Sonicast.Core.Audio;
using Sonicast.Core.Buffers;
using Sonicast.Core.Capture;
using Sonicast.Core.Engine;
using Sonicast.Core.Rendering;

const int SampleRate = 48000;
const int BlockFrames = 480;
int[] endpointCounts = [1, 2, 3, 5, 8, 10, 32, 64];
int seconds = args.Length == 0 ? 3 : int.Parse(args[0], System.Globalization.CultureInfo.InvariantCulture);
if (seconds is < 1 or > 120)
{
    throw new ArgumentOutOfRangeException(nameof(args), "Duration must be 1–120 seconds per endpoint count.");
}

if (args.Length >= 2)
{
    int endpoint = int.Parse(args[1], System.Globalization.CultureInfo.InvariantCulture);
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
    triplicates = 3, computeBlocks = 8000, endpointCounts
}));
foreach (int n in endpointCounts)
{
    for (int trial = 1; trial <= 3; trial++)
    {
        Compute(n, trial);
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
    var input = new float[BlockFrames * 2];
    var source = new float[input.Length];
    var target = new float[input.Length];
    var timestamps = new long[measuredBlocks];
    for (int i = 0; i < input.Length; i++)
    {
        input[i] = (float)Math.Sin(i * 0.09) * 0.18f;
    }

    double checksum = 0;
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
        kind = "compute", n, trial, framesPerSecond = measuredBlocks * (double)BlockFrames * n / elapsed.TotalSeconds,
        wallMs = elapsed.TotalMilliseconds, cpuMs, managedBytes = alloc,
        p50Us = QuantileUs(timestamps, 0.50), p95Us = QuantileUs(timestamps, 0.95),
        p99Us = QuantileUs(timestamps, 0.99), fillFrames = readers[0].AvailableFrames,
        underruns = readers.Sum(r => r.UnderrunCount), overruns = readers.Sum(r => r.OverrunCount),
        droppedFrames = readers.Sum(r => r.DroppedFrames), checksum
    }));

    void Block(int i)
    {
        ring.Write(input);
        for (int j = 0; j < readers.Length; j++)
        {
            readers[j].Read(source);
            mapper.Map(source, target, BlockFrames, 0.9f);
            checksum += target[(i + j) % target.Length];
        }
    }
}

void Pace(int n)
{
    var sinks = Enumerable.Range(0, n).Select(i => new PacedSink(i, seconds)).ToArray();
    long startupAllocatedBefore = GC.GetAllocatedBytesForCurrentThread();
#pragma warning disable CA2000 // The engine owns and disposes its source.
    using var engine = new SonicastEngine(new ToneSource(), sinks, new EngineOptions());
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
        kind = "paced", n, wallMs = wall.TotalMilliseconds, cpuMs, managedBytes, startupManagedBytes,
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
        wakeP99Us = wakeLateness.Length == 0 ? (double?)null : QuantileUs(wakeLateness, 0.99),
        stopMs, stopProblems = stopProblems.Count
    }));

    if (after.FailedEndpoints != 0 || after.SourceFault is not null || stopProblems.Count != 0 ||
        after.Endpoints.Count != n || sinks.Any(s => s.InvalidWrites != 0 || s.NonSilentWrites == 0))
    {
        throw new InvalidOperationException($"Synthetic session failed for {n} endpoints: {startResult}");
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

sealed class PacedSink(int index, int seconds) : IRenderSink
{
    private const int Frames = 480;
    private static readonly long Period = Stopwatch.Frequency / 100;
    private long _next;
    public long[] Lateness { get; } = new long[(seconds + 2) * 100];
    public int LatenessCount { get; private set; }
    public int NonSilentWrites { get; private set; }
    public int InvalidWrites { get; private set; }
    public string EndpointId { get; } = $"synthetic:{index}";
    public string DisplayName => EndpointId;
    public AudioFormat Format { get; private set; }
    public int BufferFrames => Frames;
    public double? StreamLatencyMilliseconds => null;
    public void Initialize(int sampleRate) => Format = AudioFormat.Float32(sampleRate, 2);
    public void Start() => _next = Stopwatch.GetTimestamp() + Period;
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

        _next = late > Period * 5 ? now + Period : _next + Period;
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
        timing = default;
        return false;
    }
}
