using System.Runtime.Versioning;
using Sonicast.Core.Engine;

namespace Sonicast.Core.Tests;

public sealed class DependencyBoundaryTests
{
    [Fact]
    public void CoreTargetsPortableDotNetAndDependsOnlyOnTheRuntime()
    {
        var assembly = typeof(SonicastEngine).Assembly;
        var framework = Assert.Single(assembly.GetCustomAttributes(typeof(TargetFrameworkAttribute), false));

        Assert.Equal(".NETCoreApp,Version=v10.0", ((TargetFrameworkAttribute)framework).FrameworkName);
        Assert.Empty(assembly.GetCustomAttributes(typeof(SupportedOSPlatformAttribute), false));
        Assert.All(assembly.GetReferencedAssemblies(), reference => Assert.StartsWith("System.", reference.Name));
    }
}
