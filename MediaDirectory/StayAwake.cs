using System.Runtime.InteropServices;

namespace MediaDirectory;

/// <summary>
/// Keeps an idle PC from going to standby until it is disposed; the screen may still turn off, and no power setting changes.
/// Windows keeps the request per thread, so create and dispose it on the same one (the UI thread, around an await), and do
/// not nest it: the first one disposed ends it. <see cref="OperationGate"/> holds one during every operation; nothing else should.
/// </summary>
internal sealed class StayAwake : IDisposable
{
    internal const uint Continuous = 0x80000000; // ES_CONTINUOUS
    internal const uint SystemRequired = 0x00000001; // ES_SYSTEM_REQUIRED

    public StayAwake() => _ = SetThreadExecutionState(Continuous | SystemRequired);

    public void Dispose() => _ = SetThreadExecutionState(Continuous);

    /// <summary>Sets this thread's request and returns the one before it (0 when Windows refused).</summary>
    [DllImport("kernel32.dll")]
    internal static extern uint SetThreadExecutionState(uint flags);
}
