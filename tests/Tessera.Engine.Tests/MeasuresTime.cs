namespace Tessera.Engine.Tests;

/// <summary>
/// Tests that fail when something takes too long. They run one after the other when all other tests are done: beside other tests they would
/// measure how busy the computer is.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class MeasuresTime
{
    public const string Name = "Measures time";
}
