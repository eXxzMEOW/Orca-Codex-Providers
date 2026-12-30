using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Rectangle = System.Drawing.Rectangle;

// Orca 1.4.313 gives workers a status command, but no popup or anchor rect.
// Use the client edge of Orca itself, never another application's window.
internal sealed class Anchor
{
    [StructLayout(LayoutKind.Sequential)] private struct Point { public int X,Y; }
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left,Top,Right,Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo { public int Size; public Rect Monitor, Work; public uint Flags; }
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    private delegate bool EnumWindow(IntPtr hwnd, IntPtr data);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindow callback, IntPtr data);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hwnd, out Rect rect);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr hwnd, ref Point point);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags);
    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool SetProcessDpiAwarenessContext(IntPtr mode);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
    [DllImport("gdi32.dll")] private static extern uint GetPixel(IntPtr dc, int x, int y);

    private readonly IntPtr host;
    private readonly double scale;
    private readonly int left, bottom;
    internal readonly bool Dark;

    internal static void EnableDpi()
    {
        try { SetProcessDpiAwarenessContext(new IntPtr(-4)); } catch (EntryPointNotFoundException) { }
    }

    private static IntPtr OrcaWindow(IntPtr foreground)
    {
        var processes = new HashSet<int>();
        foreach (Process process in Process.GetProcessesByName("Orca"))
            using (process) processes.Add(process.Id);
        // Electron's MainWindowHandle may point to a 50 x 50 utility window
        // at the bottom right. Prefer the active client, then the largest one
        // on this desktop. Never place against another application's window.
        IntPtr main = IntPtr.Zero;
        long best = 0;
        EnumWindows(delegate(IntPtr hwnd,IntPtr data) {
            uint pid; Rect area;
            if (!IsWindowVisible(hwnd) || IsIconic(hwnd) || GetWindowThreadProcessId(hwnd,out pid) == 0 ||
                !processes.Contains((int)pid) || !GetClientRect(hwnd,out area) || !IsClient(area.Right,area.Bottom)) return true;
            if (hwnd == foreground) { main = hwnd; return false; }
            long size = (long)area.Right*area.Bottom;
            if (size > best) { main = hwnd; best = size; }
            return true;
        }, IntPtr.Zero);
        return main;
    }

    internal static bool IsClient(int width, int height) { return width >= 240 && height >= 140; }

    // Only the color of the blank bottom margin of the status bar is needed.
    private static bool IsDark(IntPtr hwnd, Rect area)
    {
        IntPtr dc = GetDC(hwnd);
        if (dc == IntPtr.Zero) return true;
        try
        {
            uint rgb = GetPixel(dc, Math.Max(1, area.Right / 2), area.Bottom - 3);
            if (rgb == 0xffffffff) return true;
            return (rgb & 255)*3 + ((rgb >> 8) & 255)*6 + ((rgb >> 16) & 255) < 1350;
        }
        finally { ReleaseDC(hwnd, dc); }
    }

    internal Anchor()
    {
        IntPtr foreground = GetForegroundWindow();
        host = OrcaWindow(foreground);
        scale = 1;
        try { if (host != IntPtr.Zero) scale = Math.Max(1, GetDpiForWindow(host)/96.0); }
        catch (EntryPointNotFoundException) { }
        Rect area;
        Point origin = new Point();
        if (host == IntPtr.Zero || !GetClientRect(host, out area) || !ClientToScreen(host, ref origin))
        {
            var work = WorkArea();
            Dark = true; left = work.Left + Px(2); bottom = work.Bottom - Px(15); return;
        }
        Dark = IsDark(host, area);
        left = origin.X + Px(2);
        bottom = origin.Y + area.Bottom - Px(24 + 5 - 14);
        Point cursor;
        if (GetCursorPos(out cursor) && cursor.Y > origin.Y + area.Bottom - Px(32) && cursor.Y < origin.Y + area.Bottom &&
            cursor.X > origin.X + Px(155) && cursor.X < origin.X + area.Right/2)
            left = cursor.X - Px(63);
    }

    private int Px(double dip) { return (int)Math.Round(dip * scale); }

    private Rectangle WorkArea()
    {
        // Read rcWork again after display or taskbar changes. All coordinates
        // used for placement are physical pixels, including negative origins.
        var info = new MonitorInfo { Size = Marshal.SizeOf(typeof(MonitorInfo)) };
        if (GetMonitorInfo(MonitorFromWindow(host, 2), ref info))
            return Rectangle.FromLTRB(info.Work.Left, info.Work.Top, info.Work.Right, info.Work.Bottom);
        return System.Windows.Forms.Screen.FromHandle(host).WorkingArea;
    }

    internal static Rectangle Fit(Rectangle work, int left, int bottom, int width, int height, int margin)
    {
        int pad = Math.Max(0, Math.Min(margin, (Math.Min(work.Width,work.Height)-1)/2));
        work.Inflate(-pad,-pad);
        width = Math.Min(width,work.Width);
        height = Math.Min(height,work.Height);
        int x = Math.Max(work.Left, Math.Min(left, work.Right - width));
        int y = Math.Max(work.Top, Math.Min(bottom, work.Bottom) - height);
        return new Rectangle(x,y,width,height);
    }

    private void Limit(Window window, Rectangle work)
    {
        var size = Fit(work, left, bottom, work.Width, work.Height, Px(6));
        window.MaxWidth = Math.Max(1, Math.Floor(size.Width / scale));
        window.MaxHeight = Math.Max(1, Math.Floor(size.Height / scale));
    }

    internal bool OverStatusBar()
    {
        Rect area;
        Point cursor, origin = new Point();
        return host != IntPtr.Zero && GetClientRect(host, out area) && ClientToScreen(host, ref origin) &&
            GetCursorPos(out cursor) && cursor.X >= origin.X && cursor.X < origin.X + area.Right / 2 &&
            cursor.Y >= origin.Y + area.Bottom - Px(32) && cursor.Y < origin.Y + area.Bottom;
    }

    // Show() can leave a reused, unowned HWND below Orca. In particular, a
    // popup that never received activation won't get a Deactivated event.
    internal static bool Behind(IntPtr popup, IntPtr client, out IntPtr aboveClient)
    {
        aboveClient = IntPtr.Zero;
        if (popup == IntPtr.Zero || client == IntPtr.Zero || popup == client) return false;
        bool behind = false;
        IntPtr previous = IntPtr.Zero;
        EnumWindows(delegate(IntPtr hwnd, IntPtr data) {
            if (hwnd == popup) return false;
            if (hwnd == client) { behind = true; return false; }
            previous = hwnd;
            return true;
        }, IntPtr.Zero);
        aboveClient = previous;
        return behind;
    }

    internal bool Covers(Window window)
    {
        IntPtr unused;
        return Behind(new WindowInteropHelper(window).Handle, host, out unused);
    }

    internal static void RaiseOver(IntPtr popup, IntPtr client)
    {
        IntPtr above;
        if (!Behind(popup, client, out above)) return;
        // Insert immediately above the client, even at the boundary below
        // topmost windows. HWND_TOP alone can leave the popup behind Orca.
        const uint moveInStack = 0x0213; // no move, resize, activation or owner reorder
        const int exStyle = -20, topmost = 8;
        SetWindowPos(popup, above, 0, 0, 0, 0, moveInStack);
        // A successful call need not change the order. Recheck once in case
        // the preceding window disappeared or moved during activation.
        if (Behind(popup, client, out above))
            SetWindowPos(popup, above, 0, 0, 0, 0, moveInStack);
        // The window above Orca may have changed bands during the call.
        if ((GetWindowLong(popup, exStyle) & topmost) != 0)
            SetWindowPos(popup, new IntPtr(-2), 0, 0, 0, 0, moveInStack); // HWND_NOTOPMOST
    }

    internal void Present(Window window)
    {
        // Use Orca only as a reference rectangle. Assigning a cross-process
        // HWND owner links the popup's activation and minimize chain to Orca.
        window.ShowActivated = host != IntPtr.Zero && host == GetForegroundWindow();
        Limit(window, WorkArea());
        Place(window);
        window.Show();
        Place(window);
        if (!window.IsActive && host != IntPtr.Zero && host == GetForegroundWindow()) window.Activate();
        RaiseOver(new WindowInteropHelper(window).Handle, host);
    }

    internal void Place(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        Rect frame;
        if (handle == IntPtr.Zero || !GetWindowRect(handle, out frame)) return;
        var work = WorkArea();
        Limit(window, work);
        var target = Fit(work, left, bottom, frame.Right-frame.Left, frame.Bottom-frame.Top, Px(6));
        if (target.Left != frame.Left || target.Top != frame.Top || target.Width != frame.Right-frame.Left || target.Height != frame.Bottom-frame.Top)
            SetWindowPos(handle, IntPtr.Zero, target.X, target.Y, target.Width, target.Height, 0x0014); // no z-order or activation
    }
}
