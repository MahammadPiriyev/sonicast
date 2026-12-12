using NAudio.CoreAudioApi;
using Sonicast.Audio.Windows;

namespace Sonicast.Audio.Windows.Tests.Hardware;

/// <summary>Rule R2 guard tests (deterministic, no device access; lives here because of file ownership).</summary>
public sealed class ProcessLoopbackGuardTests
{
    [Fact]
    public void Own_pid_with_exclude_is_accepted() =>
        ProcessLoopbackSource.ValidateTarget((uint)Environment.ProcessId, ProcessLoopbackMode.ExcludeTargetProcessTree);

    [Fact]
    public void Foreign_pid_is_rejected() =>
        Assert.Throws<InvalidOperationException>(() =>
            ProcessLoopbackSource.ValidateTarget((uint)Environment.ProcessId + 1, ProcessLoopbackMode.ExcludeTargetProcessTree));

    [Fact]
    public void Include_mode_is_rejected() =>
        Assert.Throws<InvalidOperationException>(() =>
            ProcessLoopbackSource.ValidateTarget((uint)Environment.ProcessId, ProcessLoopbackMode.IncludeTargetProcessTree));
}
