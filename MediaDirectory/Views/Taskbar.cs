using System.Runtime.InteropServices;

namespace MediaDirectory;

/// <summary>
/// The window's button on the Windows taskbar: a progress bar while an operation runs (green, red when it stopped on an
/// error) and a flash when it ends while another window is in front. Does nothing where the taskbar is not available.
/// </summary>
internal sealed class Taskbar(Form window)
{
    private const uint NoProgress = 0;
    private const uint Indeterminate = 0x1;
    private const uint Normal = 0x2;
    private const uint Error = 0x4;

    private ITaskbarList3? _list;
    private bool _tried;

    /// <summary>An operation started: a moving bar until it tells how far it is.</summary>
    public void Started() => SetState(Indeterminate);

    /// <summary>How far the operation is, 0 to 1.</summary>
    public void Progress(double fraction)
    {
        if (List() is { } list && window.IsHandleCreated)
        {
            list.SetProgressState(window.Handle, Normal);
            list.SetProgressValue(window.Handle, (ulong)Math.Round(fraction * 1000), 1000);
        }
    }

    /// <summary>
    /// The operation ended: the bar goes, or stays red after an error until the window is used again; the button flashes
    /// when another window is in front.
    /// </summary>
    public void Ended(bool failed)
    {
        if (failed)
        {
            Progress(1);
            SetState(Error);
        }
        else
        {
            SetState(NoProgress);
        }

        if (Form.ActiveForm != window && window.IsHandleCreated)
        {
            var info = new FlashInfo
            {
                Size = (uint)Marshal.SizeOf<FlashInfo>(),
                Window = window.Handle,
                Flags = FlashTray | FlashUntilForeground,
                Count = 0,
                Timeout = 0,
            };
            _ = FlashWindowEx(ref info);
        }
    }

    /// <summary>The window is in front again: a red bar left by an error has been seen.</summary>
    public void Seen(bool running)
    {
        if (!running)
        {
            SetState(NoProgress);
        }
    }

    private void SetState(uint state)
    {
        if (List() is { } list && window.IsHandleCreated)
        {
            list.SetProgressState(window.Handle, state);
        }
    }

    private ITaskbarList3? List()
    {
        if (!_tried)
        {
            _tried = true;
            try
            {
                var list = (ITaskbarList3)new TaskbarInstance();
                list.HrInit();
                _list = list;
            }
            catch (Exception ex) when (ex is COMException or InvalidCastException)
            {
                _list = null; // no taskbar (Windows Server core, some remote sessions): nothing to show
            }
        }

        return _list;
    }

    private const uint FlashTray = 0x2;
    private const uint FlashUntilForeground = 0xC;

    [StructLayout(LayoutKind.Sequential)]
    private struct FlashInfo
    {
        public uint Size;
        public IntPtr Window;
        public uint Flags;
        public uint Count;
        public uint Timeout;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FlashWindowEx(ref FlashInfo info);

    [ComImport]
    [Guid("56FDF344-FD6D-11d0-958A-006097C9A090")]
    [ClassInterface(ClassInterfaceType.None)]
    private class TaskbarInstance;

    /// <summary>The parts of ITaskbarList3 used here, in the order of its vtable.</summary>
    [ComImport]
    [Guid("ea1afb91-9e28-4b86-90e9-9e9f8a5eefaf")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITaskbarList3
    {
        void HrInit();
        void AddTab(IntPtr window);
        void DeleteTab(IntPtr window);
        void ActivateTab(IntPtr window);
        void SetActiveAlt(IntPtr window);
        void MarkFullscreenWindow(IntPtr window, [MarshalAs(UnmanagedType.Bool)] bool fullscreen);
        void SetProgressValue(IntPtr window, ulong completed, ulong total);
        void SetProgressState(IntPtr window, uint state);
    }
}
