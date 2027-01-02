using NUnit.Framework;

/// <summary>
/// Many tests run at the same time here, each with an app, a model and a loop of its own. The thread pool begins with one
/// thread for each core and adds others slowly. Without more of them, a test that measures a wait would measure that.
/// </summary>
[SetUpFixture]
public sealed class TestThreads
{
    [OneTimeSetUp]
    public void EnoughForAll() => ThreadPool.SetMinThreads(256, 256);

    /// <summary>Nothing runs in a terminal unless a test says so, whatever runs on the computer that tests.</summary>
    [OneTimeSetUp]
    public void NothingInTheTerminals() => Benson.Core.Brain.WindowSwitch.Programs = static () => new HashSet<string>();
}
