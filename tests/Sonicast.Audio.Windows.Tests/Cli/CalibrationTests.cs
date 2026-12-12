using Sonicast.Audio.Windows;
using Sonicast.Cli;
using Sonicast.Cli.Commands;
using Sonicast.Core.Audio;
using Sonicast.Core.Endpoints;

namespace Sonicast.Audio.Windows.Tests.Cli;

public sealed class CalibrationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "sonicast-calibration-test-" + Guid.NewGuid().ToString("N"));
    private static readonly DateTimeOffset Now = new(2026, 12, 12, 12, 0, 0, TimeSpan.Zero);
    private static readonly EndpointInfo First = Endpoint("aabb1234");
    private static readonly EndpointInfo Second = Endpoint("bbaa1234");
    private static readonly EndpointInfo Unselected = Endpoint("aaaa3333");

    [Fact]
    public void SaveReadAndResetAreBatchedPerProfileWithNoRawEndpointIdentifier()
    {
        var store = new CalibrationStore(_root);
        store.Set("My_pair", First, 120, 6, Now);
        store.Set("MY_PAIR", Second, 0, null, Now);
        store.Set("other", First, 250, 12, Now);
        var entries = new CalibrationStore(_root).Read("my_pair").Entries;
        var saved = entries[CalibrationStore.Key(First.Id)];
        Assert.Equal(2, entries.Count);
        Assert.Equal(120, saved.DelayMilliseconds);
        Assert.Equal<double?>(6, saved.UncertaintyMilliseconds);
        Assert.Equal(Now, saved.CalibratedAtUtc);
        Assert.Equal(First.MixFormat, saved.MixFormat);
        Assert.DoesNotContain(First.Id, File.ReadAllText(Path.Combine(_root, "profile-my_pair.json")));

        store.Reset("my_pair", First.Id);
        Assert.Single(store.Read("my_pair").Entries);
        store.Reset("my_pair", null);
        Assert.Empty(store.Read("my_pair").Entries);
        Assert.Single(store.Read("other").Entries);
    }

    [Fact]
    public void TimingChangesAndStaleProfilesAreRejected()
    {
        var store = new CalibrationStore(_root);
        store.Set("pair", First, 120, 6, Now);
        var saved = store.Read("pair").Entries[CalibrationStore.Key(First.Id)];
        Assert.Null(CalibrationStore.InvalidReason(saved, First, Now));
        Assert.NotNull(CalibrationStore.InvalidReason(saved, First with { MixFormat = AudioFormat.Float32(96_000, 2) }, Now));
        Assert.NotNull(CalibrationStore.InvalidReason(saved, First, Now.AddDays(31)));
        Assert.NotNull(CalibrationStore.InvalidReason(saved, First, Now.AddDays(-1)));
        Assert.NotNull(CalibrationStore.InvalidReason(saved, First with { State = EndpointState.Unplugged }, Now));
    }

    [Theory]
    [InlineData("../outside")]
    [InlineData("a/b")]
    [InlineData("")]
    [InlineData("a.b")]
    public void InvalidProfilePathIsRejected(string name)
    {
        var store = new CalibrationStore(_root);
        Assert.Throws<CalibrationException>(() => store.Read(name));
    }

    [Fact]
    public void CorruptProfileCanBeReset()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "profile-pair.json"), "{");
        var store = new CalibrationStore(_root);
        Assert.Throws<CalibrationException>(() => store.Read("pair"));
        store.Reset("pair", null);
        Assert.Empty(store.Read("pair").Entries);
    }

    [Fact]
    public void ExplicitDelayOverridesProfileAndEndpointsUseResolvedId()
    {
        var store = new CalibrationStore(_root);
        store.Set("pair", First, 120, null, Now.AddDays(-31));
        store.Set("pair", Second, 30.5, null, Now);
        var options = SyncCommandOptions.Parse(ParsedArgs.Parse(
            ["start", "--sync", "--delay", "1=100", "--profile", "pair"]));
        var resolver = new EndpointResolver(new FakeCatalog(First, Second, Unselected));
        var delays = options.Resolve(resolver, [First, Second], store, Now, _ => { });
        Assert.Equal(100, delays[First.Id]);
        Assert.Equal(30.5, delays[Second.Id]);
    }

    [Fact]
    public void StaleProfileAndManualNonTargetAreRejectedBeforeAudioStarts()
    {
        var store = new CalibrationStore(_root);
        store.Set("pair", First, 120, null, Now.AddDays(-31));
        var resolver = new EndpointResolver(new FakeCatalog(First, Second, Unselected));
        var stale = SyncCommandOptions.Parse(ParsedArgs.Parse(["start", "--sync", "--profile", "pair"]));
        Assert.Throws<UsageException>(() => stale.Resolve(resolver, [First, Second], store, Now, _ => { }));
        var unselected = SyncCommandOptions.Parse(ParsedArgs.Parse(["start", "--sync", "--delay", "3=100"]));
        Assert.Throws<UsageException>(() => unselected.Resolve(resolver, [First, Second], null, Now, _ => { }));
    }

    [Theory]
    [InlineData("1=-20")]
    [InlineData("1=NaN")]
    [InlineData("1=Infinity")]
    [InlineData("1=1001")]
    public void InvalidDelayIsRejected(string setting)
    {
        var resolver = new EndpointResolver(new FakeCatalog(First, Second));
        var options = SyncCommandOptions.Parse(ParsedArgs.Parse(["start", "--sync", "--delay", setting]));
        Assert.Throws<UsageException>(() => options.Resolve(resolver, [First, Second], null, Now, _ => { }));
    }

    [Fact]
    public void DelayAndProfileRequireOptIn()
    {
        Assert.Throws<UsageException>(() => SyncCommandOptions.Parse(ParsedArgs.Parse(["start", "--delay", "1=10"])));
        Assert.Throws<UsageException>(() => SyncCommandOptions.Parse(ParsedArgs.Parse(["start", "--profile", "pair"])));
        Assert.False(SyncCommandOptions.Parse(ParsedArgs.Parse(["start"])).Enabled);
    }

    [Fact]
    public void LockFileIsNotLeftBehindAfterSetOrReset()
    {
        var store = new CalibrationStore(_root);
        store.Set("pair", First, 10, null, Now);
        Assert.Empty(Directory.GetFiles(_root, "*.lock"));
        store.Reset("pair", First.Id);
        store.Reset("pair", null);
        Assert.Empty(Directory.GetFiles(_root, "*.lock"));
        Assert.Empty(Directory.GetFiles(_root, "*.tmp"));
    }

    [Fact]
    public void ConcurrentWriterIsReportedAsLockedAndLockIsReleasedAfterwards()
    {
        Directory.CreateDirectory(_root);
        var lockPath = Path.Combine(_root, "profile-pair.json.lock");
        var store = new CalibrationStore(_root);
        using (new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            var ex = Assert.Throws<CalibrationException>(() => store.Set("pair", First, 10, null, Now));
            Assert.Contains("locked", ex.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Throws<CalibrationException>(() => store.Reset("pair", null));
        }

        File.Delete(lockPath);
        store.Set("pair", First, 10, null, Now);
        Assert.Single(store.Read("pair").Entries);
    }

    [Fact]
    public void ParallelWritersAllSucceedOrReportLockedAndNeverCorruptTheProfile()
    {
        var store = new CalibrationStore(_root);
        var endpoints = Enumerable.Range(0, 6).Select(i => Endpoint($"aa{i:D6}")).ToArray();
        Parallel.ForEach(endpoints, e =>
        {
            for (var attempt = 0; attempt < 50; attempt++)
            {
                try
                {
                    store.Set("pair", e, 5, null, Now);
                    return;
                }
                catch (CalibrationException)
                {
                    Thread.Sleep(10);
                }
            }

            Assert.Fail("writer never acquired the lock");
        });
        Assert.Equal(endpoints.Length, store.Read("pair").Entries.Count);
        Assert.Empty(Directory.GetFiles(_root, "*.lock"));
    }

    [Fact]
    public void PermissionAndIoErrorsAreUsageErrorsNotInternalErrors()
    {
        // A directory where the profile file should be makes read, replace and delete fail with access/IO errors.
        Directory.CreateDirectory(Path.Combine(_root, "profile-pair.json"));
        var store = new CalibrationStore(_root);
        Assert.Throws<CalibrationException>(() => store.Read("pair"));
        Assert.Throws<CalibrationException>(() => store.Set("pair", First, 10, null, Now));
        Assert.Throws<CalibrationException>(() => store.Reset("pair", null));
    }

    [Fact]
    public void UnusableStorageDirectoryIsAUsageError()
    {
        Directory.CreateDirectory(_root);
        var blocker = Path.Combine(_root, "file-in-the-way");
        File.WriteAllText(blocker, "x");
        var store = new CalibrationStore(Path.Combine(blocker, "sub"));
        Assert.Throws<CalibrationException>(() => store.Set("pair", First, 10, null, Now));
    }

    [Fact]
    public void OutputLatencyIsStoredWithEvidenceAndOldProfilesStillLoad()
    {
        var store = new CalibrationStore(_root);
        store.Set("pair", First, 0, null, Now, 180, CalibrationStore.EvidenceMeasured);
        var saved = store.Read("pair").Entries[CalibrationStore.Key(First.Id)];
        Assert.Equal<double?>(180, saved.OutputLatencyMilliseconds);
        Assert.Equal("measured", saved.OutputLatencyEvidence);

        var key = CalibrationStore.Key(Second.Id);
        File.WriteAllText(Path.Combine(_root, "profile-old.json"),
            "{\"Version\":1,\"Entries\":{\"" + key + "\":{\"DelayMilliseconds\":12,\"UncertaintyMilliseconds\":null," +
            "\"CalibratedAtUtc\":\"2026-12-12T12:00:00+00:00\",\"MixFormat\":" +
            System.Text.Json.JsonSerializer.Serialize(Second.MixFormat) + ",\"Transport\":0}}}");
        var old = store.Read("old").Entries[key];
        Assert.Equal(12, old.DelayMilliseconds);
        Assert.Null(old.OutputLatencyMilliseconds);
        Assert.Null(old.OutputLatencyEvidence);
    }

    [Theory]
    [InlineData(-1, "measured")]
    [InlineData(1001, "measured")]
    [InlineData(double.NaN, "measured")]
    [InlineData(10, "guess")]
    [InlineData(10, null)]
    public void InvalidOutputLatencyIsRejected(double latency, string? kind)
    {
        var store = new CalibrationStore(_root);
        Assert.Throws<CalibrationException>(() => store.Set("pair", First, 0, null, Now, latency, kind));
    }

    [Fact]
    public void OutputLatencyResolvesOnlyForValidSelectedTargets()
    {
        var store = new CalibrationStore(_root);
        store.Set("pair", First, 0, null, Now, 150, CalibrationStore.EvidenceEstimated);
        store.Set("pair", Second, 0, null, Now.AddDays(-31), 90, CalibrationStore.EvidenceMeasured);
        var options = SyncCommandOptions.Parse(ParsedArgs.Parse(["start", "--sync", "--profile", "pair"]));
        var latencies = options.ResolveOutputLatencies([First, Second], store, Now);
        Assert.Equal(150, latencies[First.Id]);
        Assert.False(latencies.ContainsKey(Second.Id));
    }

    [Fact]
    public void OnlyMeasuredOutputLatenciesAreReportedAsMeasured()
    {
        var store = new CalibrationStore(_root);
        store.Set("pair", First, 0, null, Now, 150, CalibrationStore.EvidenceEstimated);
        store.Set("pair", Second, 0, null, Now, 12, CalibrationStore.EvidenceMeasured);
        var options = SyncCommandOptions.Parse(ParsedArgs.Parse(["start", "--sync", "--profile", "pair"]));
        var measured = options.ResolveMeasuredOutputLatencyIds([First, Second], store, Now);
        Assert.Equal([Second.Id], measured);
    }

    [Fact]
    public void CalibrateSetValidatesOutputLatencyOptions()
    {
        var catalog = new FakeCatalog(First);
        var store = new CalibrationStore(_root);
        int Run(params string[] a) => CalibrateCommand.Run(ParsedArgs.Parse(a), () => new EndpointResolver(catalog), store, Now);
        Assert.Equal(0, Run("calibrate", "set", "--profile", "p", "--endpoint", "1", "--output-latency-ms", "120", "--output-latency-kind", "measured"));
        var entry = store.Read("p").Entries[CalibrationStore.Key(First.Id)];
        Assert.Equal(0, entry.DelayMilliseconds);
        Assert.Equal("measured", entry.OutputLatencyEvidence);
        Assert.Equal(0, Run("calibrate", "set", "--profile", "q", "--endpoint", "1", "--output-latency-ms", "50"));
        Assert.Equal("estimated", store.Read("q").Entries[CalibrationStore.Key(First.Id)].OutputLatencyEvidence);
        Assert.Throws<UsageException>(() => Run("calibrate", "set", "--profile", "p", "--endpoint", "1", "--output-latency-ms", "1001"));
        Assert.Throws<UsageException>(() => Run("calibrate", "set", "--profile", "p", "--endpoint", "1", "--output-latency-ms", "5", "--output-latency-kind", "guess"));
        Assert.Throws<UsageException>(() => Run("calibrate", "set", "--profile", "p", "--endpoint", "1", "--delay-ms", "5", "--output-latency-kind", "measured"));
        Assert.Throws<UsageException>(() => Run("calibrate", "set", "--profile", "p", "--endpoint", "1"));
    }

    private static EndpointInfo Endpoint(string shortId) => new()
    {
        Id = $"{{0.0.0.00000000}}.{{{shortId}-0000-0000-0000-000000000000}}",
        FriendlyName = "Synthetic endpoint",
        State = EndpointState.Active,
        MixFormat = AudioFormat.Float32(48_000, 2),
    };

    private sealed class FakeCatalog(params EndpointInfo[] endpoints) : IEndpointCatalog
    {
        public IReadOnlyList<EndpointInfo> GetRenderEndpoints(bool includeInactive) => endpoints;
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }
}
