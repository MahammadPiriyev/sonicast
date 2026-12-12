namespace Sonicast.Core.Tests.Engine;

/// <summary>
/// Engine tests run real threads paced by real time and measure thread/handle counts, so they must not overlap
/// each other or other test collections.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class EngineCollection
{
    public const string Name = "Engine (serial)";
}
