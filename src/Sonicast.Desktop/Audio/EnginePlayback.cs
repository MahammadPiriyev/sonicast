using Sonicast.Core.Endpoints;
using Sonicast.Core.Engine;
using Sonicast.Core.Rendering;

namespace Sonicast.Desktop.Audio;

internal interface IPlaybackDevices
{
    IReadOnlyList<EndpointInfo> ReadOutputs();
    IReadOnlyList<string>? ReadNative();
    SonicastEngine CreateEngine(PlaybackRequest request, PlaybackRun run);
    bool Attach(SonicastEngine engine, PlaybackRequest request, EndpointInfo endpoint, OutputRequest output,
        out string? error, out string? notice);
}

// One control thread owns the capture generation, device catalog, retry deadlines and render pipelines.
internal sealed class EnginePlayback(IPlaybackDevices devices, PlaybackRequest request, PlaybackRun run, string? notice = null)
{
    private const int SnapshotInterval = 250;
    private const int WakeDelay = 1000;
    private const int StableTime = 30_000;
    private const int OpenTimeout = 3000;
    private readonly Dictionary<string, Route> _routes = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _native = new(StringComparer.OrdinalIgnoreCase);
    private readonly RecoverySchedule _catalogRetry = new();
    private readonly RecoverySchedule _captureRetry = new();
    private readonly RecoverySchedule _cleanupRetry = new();
    private IReadOnlyList<EndpointInfo> _inventory = [];
    private Dictionary<string, EndpointInfo> _byId = new(StringComparer.OrdinalIgnoreCase);
    private PlaybackControls? _controls;
    private SonicastEngine? _engine;
    private SonicastEngine? _retiredEngine;
    private EngineSnapshot? _lastSnapshot;
    private bool _nativeVerified;
    private bool _catalogReady;
    private bool _refresh = true;
    private bool _suspended;
    private long _wakeAt;
    private long _nextSnapshot;
    private long _captureStartedAt;
    private string? _error;
    private string? _notice = notice;
    private string? _catalogWarning;

    public void Run()
    {
        WaitHandle[] handles = [run.Stop.WaitHandle, run.Wake];
        try
        {
            while (!run.Stop.IsCancellationRequested)
            {
                var now = Environment.TickCount64;
                ApplyControls(now);
                if (_routes.Count == 0)
                {
                    break;
                }

                ReadEvents(now);
                if (!_suspended && now >= _wakeAt)
                {
                    var refreshed = _refresh || _catalogWarning is not null && now >= _catalogRetry.Due;
                    if (refreshed)
                    {
                        RefreshCatalog(now);
                    }

                    if (_retiredEngine is not null && now >= _cleanupRetry.Due)
                    {
                        DrainOldEngine(now);
                    }

                    _engine?.DrainRetiredOutputs();
                    ObservePipelines(now);
                    OpenDueOutputs(now, refreshed);
                }

                Publish();
                var next = NextDeadline(now);
                WaitHandle.WaitAny(handles, next == long.MaxValue ? Timeout.Infinite : (int)Math.Clamp(next - Environment.TickCount64, 0, int.MaxValue));
            }
        }
        catch (Exception exception)
        {
            _error = exception.Message;
        }
        finally
        {
            StopEngine(Environment.TickCount64);
            while (_retiredEngine is not null && !run.Exit.IsCancellationRequested)
            {
                DrainOldEngine(Environment.TickCount64);
                if (_retiredEngine is not null)
                {
                    run.Publish(new PlaybackState(_lastSnapshot, Error: "An audio device is still stopping. Quit Sonicast if it stays unresponsive."));
                    run.Exit.WaitHandle.WaitOne(SnapshotInterval);
                }
            }

            run.Publish(new PlaybackState(_lastSnapshot, Error: _error, Notice: _catalogWarning));
        }
    }

    private bool AutoReconnect => _controls?.AutoReconnect ?? request.AutoReconnect;

    private void ApplyControls(long now)
    {
        var controls = run.Controls;
        if (ReferenceEquals(controls, _controls))
        {
            return;
        }

        var changedPolicy = _controls is not null && _controls.AutoReconnect != controls.AutoReconnect;
        _controls = controls;
        var requested = controls.Outputs.ToDictionary(output => output.Id, StringComparer.OrdinalIgnoreCase);
        foreach (var id in _routes.Keys.Where(id => !requested.ContainsKey(id)).ToArray())
        {
            _engine?.DetachOutput(id);
            _nextSnapshot = 0;
            _routes.Remove(id);
        }

        foreach (var output in controls.Outputs)
        {
            if (!_routes.TryGetValue(output.Id, out var route))
            {
                _routes.Add(output.Id, new Route(output));
                _captureRetry.Reset(now);
                _error = null;
                _refresh = true;
            }
            else
            {
                route.Output = output;
                if (changedPolicy && !route.Attached)
                {
                    if (AutoReconnect)
                    {
                        route.Retry.Reset(now);
                        _captureRetry.Reset(now);
                        _refresh = true;
                    }
                    else
                    {
                        route.Retry.Failed(now, retry: false);
                    }
                }
            }
        }

        ApplyGains();
    }

    private void ReadEvents(long now)
    {
        while (run.TakeEvent(out var change))
        {
            switch (change.Kind)
            {
                case SessionEventKind.Endpoint:
                    _refresh = true;
                    if (change.Id is { } id && _routes.TryGetValue(id, out var route))
                    {
                        if (change.State is EndpointState.Disabled or EndpointState.NotPresent or EndpointState.Unplugged)
                        {
                            Retire(route, now, "Device disconnected.", retry: AutoReconnect);
                            route.Lifecycle = OutputLifecycle.Disconnected;
                        }
                        else if (change.State == EndpointState.Active && AutoReconnect &&
                            route.Lifecycle == OutputLifecycle.Disconnected)
                        {
                            route.Retry.Reset(now);
                            _captureRetry.Reset(now);
                        }
                    }

                    break;
                case SessionEventKind.Default:
                    _refresh = true;
                    if (change.Id is { } native && _native.Add(native))
                    {
                        // A role notification may arrive before the full default set is readable.
                        _engine?.OnNativeEndpointsChanged(_native);
                    }

                    break;
                case SessionEventKind.Suspend when !_suspended:
                    _suspended = true;
                    _notice = "Audio paused while Windows sleeps.";
                    StopEngine(now);
                    break;
                case SessionEventKind.Resume:
                    StopEngine(now);
                    _suspended = false;
                    _wakeAt = now + WakeDelay;
                    _refresh = true;
                    _captureRetry.Reset(_wakeAt);
                    _cleanupRetry.Reset(_wakeAt);
                    foreach (var output in _routes.Values)
                    {
                        ResetRoute(output, _wakeAt, AutoReconnect);
                    }

                    _notice = AutoReconnect ? "Windows resumed. Restoring selected outputs…" : "Windows resumed. Reconnect an output to continue.";
                    break;
                case SessionEventKind.Retry when change.Id is { } requested && _routes.TryGetValue(requested, out var selected):
                    selected.Retry.Reset(now);
                    _captureRetry.Reset(now);
                    _cleanupRetry.Reset(now);
                    _refresh = true;
                    _error = null;
                    break;
            }
        }
    }

    private void RefreshCatalog(long now)
    {
        _refresh = false;
        ReadNative();
        try
        {
            _inventory = devices.ReadOutputs();
            _catalogReady = true;
            var previous = _byId;
            _byId = _inventory.ToDictionary(output => output.Id, StringComparer.OrdinalIgnoreCase);
            foreach (var route in _routes.Values)
            {
                var id = route.Output.Id;
                if (!Available(id))
                {
                    Retire(route, now, "Device disconnected.", retry: AutoReconnect);
                    route.Lifecycle = OutputLifecycle.Disconnected;
                    if (!AutoReconnect)
                    {
                        route.Retry.Failed(now, retry: false);
                    }
                }
                else if (_native.Contains(id))
                {
                    Retire(route, now, "Windows is now playing directly to this device.", retry: AutoReconnect);
                    route.Lifecycle = OutputLifecycle.Protected;
                    if (!AutoReconnect)
                    {
                        route.Retry.Failed(now, retry: false);
                    }
                }
                else if (previous.GetValueOrDefault(id)?.State != EndpointState.Active ||
                    route.Lifecycle == OutputLifecycle.Protected)
                {
                    if (AutoReconnect)
                    {
                        route.Retry.Reset(now);
                        _captureRetry.Reset(now);
                    }
                    else
                    {
                        route.Lifecycle = OutputLifecycle.Available;
                    }
                }
            }
        }
        catch (Exception exception)
        {
            _catalogReady = false;
            _catalogWarning = "Could not refresh Windows audio devices. " + exception.Message;
        }

        if (_catalogWarning is null)
        {
            _catalogRetry.Reset(now);
        }
        else
        {
            _catalogRetry.Failed(now, retry: true);
        }

        ApplyGains();
    }

    private void ReadNative()
    {
        var native = devices.ReadNative();
        _nativeVerified = native is not null;
        if (native is null)
        {
            _catalogWarning = "Windows default outputs could not be verified. New outputs will wait.";
            return;
        }

        _catalogWarning = null;
        _native.Clear();
        _native.UnionWith(native);
        _engine?.OnNativeEndpointsChanged(_native);
    }

    private bool Available(string id) => _byId.GetValueOrDefault(id)?.State == EndpointState.Active;

    private void ObservePipelines(long now)
    {
        if (_engine is not { } engine)
        {
            return;
        }

        if (engine.CaptureUnavailable)
        {
            _error = engine.GetSnapshot().SourceFault ?? "Audio capture stopped.";
            if (now - _captureStartedAt >= StableTime)
            {
                _captureRetry.Reset(now);
            }

            StopEngine(now);
            _captureRetry.Failed(now, AutoReconnect);
            foreach (var route in _routes.Values)
            {
                ResetRoute(route, now, AutoReconnect);
            }

            return;
        }

        foreach (var pipeline in engine.Pipelines.ToArray())
        {
            var route = _routes[pipeline.EndpointId];
            switch (pipeline.State)
            {
                case PipelineState.Running:
                    if (!route.Verified)
                    {
                        break;
                    }

                    if (route.Lifecycle != OutputLifecycle.Active)
                    {
                        if (route.WasActive)
                        {
                            _notice = $"{Name(route)} reconnected.";
                        }

                        route.WasActive = true;
                        route.Lifecycle = OutputLifecycle.Active;
                        route.HealthySince = now;
                        route.Error = null;
                    }
                    else if (now - route.HealthySince >= StableTime)
                    {
                        route.Retry.Reset(now);
                    }

                    break;
                case PipelineState.MutedNative:
                    Retire(route, now, "Windows is now playing directly to this device.", retry: AutoReconnect);
                    route.Lifecycle = OutputLifecycle.Protected;
                    break;
                case PipelineState.Ready when now - route.OpenedAt >= OpenTimeout:
                    Retire(route, now, "The audio device did not start in time.", AutoReconnect);
                    break;
                case PipelineState.Faulted or PipelineState.Failed or PipelineState.Stopped:
                    Retire(route, now, pipeline.Error ?? "The device stopped responding.", AutoReconnect);
                    break;
            }
        }
    }

    private void OpenDueOutputs(long now, bool refreshed)
    {
        if (!_nativeVerified || !_catalogReady || _retiredEngine is not null || _engine is null && _captureRetry.Due > now)
        {
            return;
        }

        var candidates = DueOutputs(now);
        if (candidates.Length == 0)
        {
            return;
        }

        if (!refreshed)
        {
            // Re-open using a fresh endpoint fingerprint so a replaced format cannot reuse old calibration.
            RefreshCatalog(now);
            candidates = DueOutputs(now);
            if (!_nativeVerified || !_catalogReady || candidates.Length == 0)
            {
                return;
            }
        }

        if (_engine is null && !StartCapture(now))
        {
            return;
        }

        var attached = false;
        foreach (var route in candidates)
        {
            if (run.Stop.IsCancellationRequested)
            {
                return;
            }

            var id = route.Output.Id;
            if (_native.Contains(id))
            {
                route.Lifecycle = OutputLifecycle.Protected;
                continue;
            }

            route.Lifecycle = route.WasActive ? OutputLifecycle.Recovering : OutputLifecycle.Connecting;
            Publish();
            try
            {
                if (devices.Attach(_engine!, request, _byId[id], route.Output, out var error, out var notice))
                {
                    route.Attached = true;
                    route.OpenedAt = Environment.TickCount64;
                    attached = true;
                    _nextSnapshot = 0;
                    if (notice is not null)
                    {
                        _notice = notice;
                    }
                }
                else
                {
                    Fail(route, now, error ?? "Could not open this output.", AutoReconnect);
                }
            }
            catch (Exception exception)
            {
                Fail(route, now, exception.Message, AutoReconnect);
            }
        }

        // New sinks start at zero gain until the post-open native check succeeds.
        if (attached)
        {
            ReadNative();
            ApplyGains();
            if (!_nativeVerified)
            {
                _catalogRetry.Failed(now, retry: true);
            }
        }
    }

    private Route[] DueOutputs(long now) => _routes.Values.Where(route => !route.Attached && route.Retry.Due <= now &&
        Available(route.Output.Id) && !_native.Contains(route.Output.Id) &&
        _engine?.IsOutputRetiring(route.Output.Id) != true).ToArray();

    private bool StartCapture(long now)
    {
        try
        {
            _engine = devices.CreateEngine(request, run);
            _engine.OnNativeEndpointsChanged(_native);
            if (_engine.Start() == EngineStartResult.Started)
            {
                _captureStartedAt = now;
                _error = null;
                return true;
            }

            _error = _engine.GetSnapshot().SourceFault ?? "Could not start audio capture.";
        }
        catch (Exception exception)
        {
            _error = exception.Message;
        }

        StopEngine(now);
        _captureRetry.Failed(now, AutoReconnect);
        return false;
    }

    private void ApplyGains()
    {
        if (_engine is not { } engine)
        {
            return;
        }

        foreach (var pipeline in engine.Pipelines)
        {
            if (_routes.TryGetValue(pipeline.EndpointId, out var route))
            {
                route.Verified |= _nativeVerified && !_native.Contains(pipeline.EndpointId);
                pipeline.SetGain(route.Verified ? route.Output.Volume * _controls!.MasterVolume : 0f);
            }
        }
    }

    private void Retire(Route route, long now, string error, bool retry)
    {
        if (!route.Attached)
        {
            return;
        }

        _engine?.DetachOutput(route.Output.Id);
        _nextSnapshot = 0;
        if (route.Lifecycle == OutputLifecycle.Active)
        {
            _notice = $"{Name(route)} disconnected.";
        }

        route.Attached = false;
        route.Verified = false;
        Fail(route, now, error, retry);
    }

    private static void Fail(Route route, long now, string error, bool retry)
    {
        route.Error = error;
        route.Retry.Failed(now, retry);
        route.Lifecycle = route.Retry.Exhausted ? OutputLifecycle.Failed : OutputLifecycle.Recovering;
    }

    private static void ResetRoute(Route route, long now, bool retry)
    {
        route.Attached = false;
        route.Verified = false;
        route.Retry.Reset(now);
        if (!retry)
        {
            route.Retry.Failed(now, retry: false);
        }

        route.Lifecycle = retry ? OutputLifecycle.Recovering : OutputLifecycle.Available;
    }

    private string Name(Route route) => _byId.GetValueOrDefault(route.Output.Id)?.FriendlyName ?? "An output";

    private void StopEngine(long now)
    {
        if (_engine is not { } engine)
        {
            return;
        }

        _engine = null;
        var hung = engine.Stop();
        _lastSnapshot = engine.GetSnapshot();
        if (_lastSnapshot.ShutdownErrors.Count > 0)
        {
            _error = string.Join(" ", _lastSnapshot.ShutdownErrors);
        }

        if (hung.Count > 0 || !engine.TryCompleteShutdown())
        {
            _retiredEngine = engine;
            _cleanupRetry.Reset(now);
        }
        else
        {
            engine.Dispose();
        }

        foreach (var route in _routes.Values)
        {
            route.Attached = false;
            route.Verified = false;
        }
    }

    private void DrainOldEngine(long now)
    {
        if (_retiredEngine is { } retired && retired.TryCompleteShutdown())
        {
            retired.Dispose();
            _retiredEngine = null;
        }
        else
        {
            _cleanupRetry.Failed(now, retry: true);
        }
    }

    private void Publish()
    {
        var now = Environment.TickCount64;
        if (_engine is { } engine && now >= _nextSnapshot)
        {
            _lastSnapshot = engine.GetSnapshot();
            _nextSnapshot = now + SnapshotInterval;
        }

        var routes = _routes.Values.Select(route => new OutputRoute(route.Output.Id, Lifecycle(route), route.Error)).ToArray();
        var error = _retiredEngine is not null && _cleanupRetry.Exhausted
            ? "A previous audio stream did not close. Retry the output or quit Sonicast."
            : _error;
        run.Publish(new PlaybackState(_lastSnapshot, Running: true, Error: error, Notice: _catalogWarning ?? _notice,
            Inventory: _inventory, Routes: routes, Waiting: !routes.Any(route => route.Lifecycle == OutputLifecycle.Active)));
    }

    private OutputLifecycle Lifecycle(Route route)
    {
        if (_suspended)
        {
            return OutputLifecycle.Recovering;
        }

        if (!Available(route.Output.Id))
        {
            return OutputLifecycle.Disconnected;
        }

        if (_native.Contains(route.Output.Id))
        {
            return OutputLifecycle.Protected;
        }

        if (_engine is null && _error is not null)
        {
            return _captureRetry.Exhausted ? OutputLifecycle.Failed : OutputLifecycle.Recovering;
        }

        return route.Lifecycle;
    }

    private long NextDeadline(long now)
    {
        if (_suspended)
        {
            return long.MaxValue;
        }

        if (_wakeAt > now)
        {
            return _wakeAt;
        }

        var next = _engine is not null ? _nextSnapshot : long.MaxValue;
        if (_catalogWarning is not null)
        {
            next = Math.Min(next, _catalogRetry.Due);
        }

        if (_retiredEngine is not null)
        {
            return Math.Min(next, _cleanupRetry.Due);
        }

        if (_nativeVerified && _catalogReady)
        {
            foreach (var route in _routes.Values.Where(route => !route.Attached && Available(route.Output.Id) &&
                !_native.Contains(route.Output.Id) && _engine?.IsOutputRetiring(route.Output.Id) != true))
            {
                next = Math.Min(next, _engine is null ? Math.Max(_captureRetry.Due, route.Retry.Due) : route.Retry.Due);
            }
        }

        return next;
    }

    private sealed class Route(OutputRequest output)
    {
        public OutputRequest Output { get; set; } = output;
        public OutputLifecycle Lifecycle { get; set; } = OutputLifecycle.Available;
        public RecoverySchedule Retry { get; } = new();
        public bool Attached { get; set; }
        public bool Verified { get; set; }
        public bool WasActive { get; set; }
        public long HealthySince { get; set; }
        public long OpenedAt { get; set; }
        public string? Error { get; set; }
    }
}
