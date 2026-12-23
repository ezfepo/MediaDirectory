using System.Runtime.CompilerServices;

namespace MediaDirectory.Tests;

internal static class TestSetup
{
    private static readonly string Folder = Path.Combine(Path.GetTempPath(), $"md-tests-{Environment.ProcessId}");

    /// <summary>
    /// The tests take turns through their own lock file, never the one of a Media Directory window that is open, and keep
    /// their folder index apart from the person's; that folder is deleted when the test run ends.
    /// </summary>
    [ModuleInitializer]
    internal static void UseATestLockFile()
    {
        OperationGate.DefaultLockPath = Path.Combine(Folder, "operation.lock");
        LibraryIndex.CachePath = Path.Combine(Folder, "folder-index.json");
        OperationGate.DefaultLockProblem = null;
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try
            {
                Directory.Delete(Folder, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        };
    }
}
