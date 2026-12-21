using System.Runtime.CompilerServices;

namespace MediaDirectory.Tests;

internal static class TestSetup
{
    /// <summary>The tests take turns through their own lock file, never the one of a Media Directory window that is open.</summary>
    [ModuleInitializer]
    internal static void UseATestLockFile() =>
        OperationGate.DefaultLockPath = Path.Combine(Path.GetTempPath(), $"md-tests-{Environment.ProcessId}", "operation.lock");
}
