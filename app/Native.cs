using System.Runtime.InteropServices;

namespace Y70Panel;

public readonly record struct PanelMonitor(IntPtr Handle, int X, int Y, int Width, int Height);

/// <summary>Display finden und Fenster darauf platzieren.</summary>
public static class Native
{
    // EDID-Kennung des HYTE Y70 Touch
    const string HyteId = "RTD1100";

    public static PanelMonitor? FindPanel()
    {
        PanelMonitor? byId = null, byShape = null;
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr m, IntPtr _, ref RECT r, IntPtr _) =>
        {
            var mon = new PanelMonitor(m, r.L, r.T, r.R - r.L, r.B - r.T);
            var info = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
            if (GetMonitorInfo(m, ref info))
            {
                var dd = new DISPLAY_DEVICE { cb = Marshal.SizeOf<DISPLAY_DEVICE>() };
                if (EnumDisplayDevices(info.szDevice, 0, ref dd, 1) && dd.DeviceID.Contains(HyteId, StringComparison.OrdinalIgnoreCase))
                    byId = mon;
            }
            // Andere Y70-Varianten: extrem schmales Hochformat. Querformat wäre ein Ultrawide-Monitor.
            if (mon.Height >= 3 * mon.Width) byShape ??= mon;
            return true;
        }, IntPtr.Zero);
        return byId ?? byShape;
    }

    public static void MakePassive(IntPtr hwnd) =>   // nimmt Spielen nicht den Fokus, kein Alt+Tab-Eintrag
        SetWindowLong(hwnd, -20, GetWindowLong(hwnd, -20) | 0x08000000 | 0x00000080);

    public static void Place(IntPtr hwnd, PanelMonitor m, bool topmost) =>
        SetWindowPos(hwnd, topmost ? -1 : -2, m.X, m.Y, m.Width, m.Height, 0x0010);

    public static void Raise(IntPtr hwnd) => SetWindowPos(hwnd, -1, 0, 0, 0, 0, 0x0010 | 0x0001 | 0x0002);

    [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct MONITORINFOEX { public int cbSize; public RECT Monitor, Work; public int Flags; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szDevice; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct DISPLAY_DEVICE
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
        public int StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }
    delegate bool MonitorProc(IntPtr m, IntPtr dc, ref RECT r, IntPtr l);

    [DllImport("user32.dll")] static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, MonitorProc p, IntPtr l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool GetMonitorInfo(IntPtr m, ref MONITORINFOEX i);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool EnumDisplayDevices(string dev, uint i, ref DISPLAY_DEVICE d, uint flags);
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int i);
    [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h, int i, int v);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hgt, uint flags);
}
