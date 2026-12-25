namespace Tessera.Engine.Tests;

/// <summary>Measures the memory that code asks for every time it runs.</summary>
internal static class Garbage
{
    /// <summary>
    /// The least number of bytes of three runs. While other tests run, .NET now and then counts 8,168 bytes once, in different tests
    /// and for a reason that is not known. Code that really makes garbage does so in every run.
    /// </summary>
    public static long Least(Action run)
    {
        long least = long.MaxValue;
        for (int i = 0; i < 3; i++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            run();
            least = Math.Min(least, GC.GetAllocatedBytesForCurrentThread() - before);
        }
        return least;
    }
}
