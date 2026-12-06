using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace PhoneLink;

/// <summary>Liệt kê các cửa sổ đang mở (như thanh tác vụ) và chuyển / thu nhỏ / đóng chúng.</summary>
static class WindowList
{
    public sealed record Win(long h, string title, string app, string icon, bool min, bool fg);

    static readonly ConcurrentDictionary<uint, (string App, string Path)> ProcCache = new();
    static readonly ConcurrentDictionary<string, byte[]?> IconCache = new();
    static readonly int MyPid = Environment.ProcessId;

    public static List<Win> Get()
    {
        var list = new List<Win>();
        var fg = GetForegroundWindow();
        EnumWindows((h, _) =>
        {
            if (!IsTaskbarWindow(h)) return true;
            GetWindowThreadProcessId(h, out uint pid);
            if (pid == MyPid) return true;
            var title = Title(h);
            var (app, path) = ProcInfo(pid);
            list.Add(new Win(h.ToInt64(), title, app, IconKey(path), IsIconic(h), h == fg));
            return true;
        }, IntPtr.Zero);
        return list;
    }

    static bool IsTaskbarWindow(IntPtr h)
    {
        if (!IsWindowVisible(h) || GetWindowTextLength(h) == 0) return false;
        if (GetWindow(h, GW_OWNER) != IntPtr.Zero) return false;
        long ex = GetWindowLongPtr(h, GWL_EXSTYLE).ToInt64();
        if ((ex & WS_EX_TOOLWINDOW) != 0 && (ex & WS_EX_APPWINDOW) == 0) return false;
        if (DwmGetWindowAttribute(h, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0) return false;
        var cls = new StringBuilder(64);
        GetClassName(h, cls, cls.Capacity);
        return cls.ToString() is not ("Progman" or "WorkerW" or "Shell_TrayWnd");
    }

    static string Title(IntPtr h)
    {
        var sb = new StringBuilder(GetWindowTextLength(h) + 1);
        GetWindowText(h, sb, sb.Capacity);
        return sb.ToString();
    }

    static (string App, string Path) ProcInfo(uint pid) => ProcCache.GetOrAdd(pid, p =>
    {
        string path = "", app = "";
        var hp = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, p);
        if (hp != IntPtr.Zero)
        {
            var sb = new StringBuilder(1024);
            int n = sb.Capacity;
            if (QueryFullProcessImageName(hp, 0, sb, ref n)) path = sb.ToString();
            CloseHandle(hp);
        }
        try { if (path != "") app = FileVersionInfo.GetVersionInfo(path).FileDescription ?? ""; } catch { }
        if (string.IsNullOrWhiteSpace(app))
            try { app = Process.GetProcessById((int)p).ProcessName; } catch { app = "?"; }
        if (ProcCache.Count > 500) ProcCache.Clear();
        return (app.Trim(), path);
    });

    static string IconKey(string path)
    {
        if (path == "") return "";
        var key = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(Encoding.UTF8.GetBytes(path.ToLowerInvariant())))[..16];
        IconCache.GetOrAdd(key, _ =>
        {
            try
            {
                using var ico = Icon.ExtractAssociatedIcon(path);
                if (ico == null) return null;
                using var bmp = new Bitmap(ico.ToBitmap(), 32, 32);
                using var ms = new MemoryStream();
                bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
                return ms.ToArray();
            }
            catch { return null; }
        });
        return key;
    }

    public static byte[]? IconPng(string key) => IconCache.TryGetValue(key, out var b) ? b : null;

    /// <summary>Thực hiện lệnh trên một cửa sổ — chỉ khi nó đang nằm trong danh sách cửa sổ hợp lệ.</summary>
    public static bool Act(long handle, string action)
    {
        var h = new IntPtr(handle);
        if (!IsWindow(h) || !IsTaskbarWindow(h)) return false;
        GetWindowThreadProcessId(h, out uint pid);
        if (pid == MyPid) return false;
        switch (action)
        {
            case "focus":
                if (IsIconic(h)) ShowWindow(h, SW_RESTORE);
                // Windows chỉ cho app nền đưa cửa sổ lên trước nếu vừa có thao tác bàn phím
                keybd_event(VK_MENU, 0, 0, UIntPtr.Zero);
                keybd_event(VK_MENU, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
                SetForegroundWindow(h);
                BringWindowToTop(h);
                return true;
            case "min": return ShowWindow(h, SW_MINIMIZE);
            case "max": ShowWindow(h, IsZoomed(h) ? SW_RESTORE : SW_MAXIMIZE); SetForegroundWindow(h); return true;
            case "close": return PostMessage(h, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
        }
        return false;
    }

    // ---------------- Win32 ----------------
    delegate bool EnumProc(IntPtr h, IntPtr l);
    const int GW_OWNER = 4, GWL_EXSTYLE = -20, DWMWA_CLOAKED = 14;
    const long WS_EX_TOOLWINDOW = 0x80, WS_EX_APPWINDOW = 0x40000;
    const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000, WM_CLOSE = 0x10, KEYEVENTF_KEYUP = 2;
    const int SW_RESTORE = 9, SW_MINIMIZE = 6, SW_MAXIMIZE = 3;
    const byte VK_MENU = 0x12;

    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc cb, IntPtr l);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsZoomed(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, int cmd);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern IntPtr GetWindowLongPtr(IntPtr h, int i);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowTextLength(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder sb, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder sb, int n);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool BringWindowToTop(IntPtr h);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int val, int size);
    [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr hp, int flags, StringBuilder sb, ref int size);
}
