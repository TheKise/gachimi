using System.Runtime.InteropServices;

namespace PhoneLink;

/// <summary>Điều khiển chuột / bàn phím / clipboard của Windows qua SendInput.</summary>
static class InputControl
{
    [StructLayout(LayoutKind.Sequential)]
    struct MOUSEINPUT { public int dx; public int dy; public uint mouseData; public uint dwFlags; public uint time; public IntPtr dwExtraInfo; }

    [StructLayout(LayoutKind.Sequential)]
    struct KEYBDINPUT { public ushort wVk; public ushort wScan; public uint dwFlags; public uint time; public IntPtr dwExtraInfo; }

    [StructLayout(LayoutKind.Explicit)]
    struct InputUnion { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }

    [StructLayout(LayoutKind.Sequential)]
    struct INPUT { public uint type; public InputUnion u; }

    [DllImport("user32.dll", SetLastError = true)]
    static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [DllImport("user32.dll")]
    static extern bool LockWorkStation();

    const uint MOUSEEVENTF_MOVE = 0x0001, MOUSEEVENTF_WHEEL = 0x0800, MOUSEEVENTF_HWHEEL = 0x1000;
    const uint KEYEVENTF_EXTENDEDKEY = 0x1, KEYEVENTF_KEYUP = 0x2, KEYEVENTF_UNICODE = 0x4;

    static void Send(List<INPUT> list)
    {
        if (list.Count > 0) SendInput((uint)list.Count, list.ToArray(), Marshal.SizeOf<INPUT>());
    }

    static INPUT Mouse(uint flags, int dx = 0, int dy = 0, int data = 0)
    {
        var i = new INPUT { type = 0 };
        i.u.mi.dx = dx; i.u.mi.dy = dy; i.u.mi.dwFlags = flags; i.u.mi.mouseData = unchecked((uint)data);
        return i;
    }

    static INPUT Key(ushort vk, ushort scan, uint flags)
    {
        var i = new INPUT { type = 1 };
        i.u.ki.wVk = vk; i.u.ki.wScan = scan; i.u.ki.dwFlags = flags;
        return i;
    }

    static bool IsExtended(int vk) =>
        (vk >= 0x21 && vk <= 0x2E) || vk is 0x5B or 0x5C or 0x5D or 0x6F or 0x90 || (vk >= 0xA6 && vk <= 0xB7);

    public static void Move(int dx, int dy) => Send([Mouse(MOUSEEVENTF_MOVE, dx, dy)]);

    public static void Button(string b, string a)
    {
        uint down = 0x02, up = 0x04;
        if (b == "right") { down = 0x08; up = 0x10; }
        else if (b == "middle") { down = 0x20; up = 0x40; }
        var l = new List<INPUT>();
        if (a == "down") l.Add(Mouse(down));
        else if (a == "up") l.Add(Mouse(up));
        else for (int k = 0; k < (a == "dbl" ? 2 : 1); k++) { l.Add(Mouse(down)); l.Add(Mouse(up)); }
        Send(l);
    }

    public static void Scroll(int v, int h)
    {
        var l = new List<INPUT>();
        if (v != 0) l.Add(Mouse(MOUSEEVENTF_WHEEL, data: v));
        if (h != 0) l.Add(Mouse(MOUSEEVENTF_HWHEEL, data: h));
        Send(l);
    }

    public static void KeyCombo(IReadOnlyList<int> vks)
    {
        var l = new List<INPUT>();
        foreach (var vk in vks) l.Add(Key((ushort)vk, 0, IsExtended(vk) ? KEYEVENTF_EXTENDEDKEY : 0));
        for (int i = vks.Count - 1; i >= 0; i--)
            l.Add(Key((ushort)vks[i], 0, KEYEVENTF_KEYUP | (IsExtended(vks[i]) ? KEYEVENTF_EXTENDEDKEY : 0)));
        Send(l);
    }

    public static void TypeText(string s)
    {
        var l = new List<INPUT>();
        foreach (char c in s)
        {
            if (c == '\r') continue;
            if (c is '\n' or '\t')
            {
                ushort vk = (ushort)(c == '\n' ? 0x0D : 0x09);
                l.Add(Key(vk, 0, 0)); l.Add(Key(vk, 0, KEYEVENTF_KEYUP));
                continue;
            }
            l.Add(Key(0, c, KEYEVENTF_UNICODE));
            l.Add(Key(0, c, KEYEVENTF_UNICODE | KEYEVENTF_KEYUP));
            if (l.Count >= 200) { Send(l); l.Clear(); Thread.Sleep(5); }
        }
        Send(l);
    }

    public static void Lock() => LockWorkStation();

    // Clipboard cần luồng STA
    static T RunSta<T>(Func<T> f, T fallback)
    {
        T result = fallback;
        var t = new Thread(() => { try { result = f(); } catch { } });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join(5000);
        return result;
    }

    public static void ClipboardSet(string s) => RunSta(() =>
    {
        for (int i = 0; i < 10; i++)
        {
            try { if (s.Length == 0) Clipboard.Clear(); else Clipboard.SetText(s); return true; }
            catch (ExternalException) { Thread.Sleep(50); }
        }
        return false;
    }, false);

    public static string ClipboardGet() => RunSta(() =>
    {
        for (int i = 0; i < 10; i++)
        {
            try { return Clipboard.ContainsText() ? Clipboard.GetText() : ""; }
            catch (ExternalException) { Thread.Sleep(50); }
        }
        return "";
    }, "");
}
