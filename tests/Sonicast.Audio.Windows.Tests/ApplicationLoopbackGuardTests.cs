using System.Diagnostics;

namespace Sonicast.Audio.Windows.Tests;

public class ApplicationLoopbackGuardTests
{
    [Fact]
    public void ZeroProcessIdIsRejected() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new ApplicationLoopbackSource(0));

    [Fact]
    public void OwnProcessIsRejected() =>
        Assert.Throws<InvalidOperationException>(() => new ApplicationLoopbackSource((uint)Environment.ProcessId));

    [Fact]
    public void OwnParentIsRejectedBecauseItsTreeContainsThisProcess()
    {
        Assert.True(ProcessTree.IsSelfOrAncestor((uint)Environment.ProcessId));
        if (!ProcessTree.TryGetParent((uint)Environment.ProcessId, out var parentId) || parentId == 0)
        {
            Assert.Skip("Parent process is not readable on this machine.");
        }

        Assert.True(ProcessTree.IsSelfOrAncestor(parentId));
        Assert.Throws<InvalidOperationException>(() => new ApplicationLoopbackSource(parentId));
    }

    [Fact]
    public void UnrelatedProcessIsNotAnAncestor()
    {
        using var child = Process.Start(new ProcessStartInfo("cmd.exe", "/c ping -n 6 127.0.0.1 >nul") { CreateNoWindow = true, UseShellExecute = false })!;
        try
        {
            // A child is a descendant, never an ancestor, so capturing it cannot include Sonicast.
            Assert.False(ProcessTree.IsSelfOrAncestor((uint)child.Id));
        }
        finally
        {
            child.Kill(entireProcessTree: true);
        }
    }
}
