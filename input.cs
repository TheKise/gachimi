// Windows input helper for PhoneLink. Compiled at runtime by helper.ps1 (C# 5).
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

public static class PhoneLink
{
    [StructLayout(LayoutKind.Sequential)]
    public struct MOUSEINPUT { public int dx; public int dy; public uint mouseData; public uint dwFlags; public uint time; public IntPtr dwExtraInfo; }

    [StructLayout(LayoutKind.Sequential)]
    public struct KEYBDINPUT { public ushort wVk; public ushort wScan; public uint dwFlags; public uint time; public IntPtr dwExtraInfo; }

    [StructLayout(LayoutKind.Explicit)]
    public struct InputUnion { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }

    [StructLayout(LayoutKind.Sequential)]
    public struct INPUT { public uint type; public InputUnion u; }

    [DllImport("user32.dll", SetLastError = true)]
    static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [DllImport("user32.dll")]
    static extern bool LockWorkStation();

    const uint MOUSEEVENTF_MOVE = 0x0001;
    const uint MOUSEEVENTF_WHEEL = 0x0800;
    const uint MOUSEEVENTF_HWHEEL = 0x1000;
    const uint KEYEVENTF_EXTENDEDKEY = 0x1;
    const uint KEYEVENTF_KEYUP = 0x2;
    const uint KEYEVENTF_UNICODE = 0x4;

    static void Send(List<INPUT> list)
    {
        if (list.Count > 0) SendInput((uint)list.Count, list.ToArray(), Marshal.SizeOf(typeof(INPUT)));
    }

    static INPUT Mouse(uint flags, int dx, int dy, int data)
    {
        INPUT i = new INPUT();
        i.type = 0;
        i.u.mi.dx = dx;
        i.u.mi.dy = dy;
        i.u.mi.dwFlags = flags;
        i.u.mi.mouseData = unchecked((uint)data);
        return i;
    }

    static INPUT Key(ushort vk, ushort scan, uint flags)
    {
        INPUT i = new INPUT();
        i.type = 1;
        i.u.ki.wVk = vk;
        i.u.ki.wScan = scan;
        i.u.ki.dwFlags = flags;
        return i;
    }

    static bool IsExtended(int vk)
    {
        return (vk >= 0x21 && vk <= 0x2E) || vk == 0x5B || vk == 0x5C || vk == 0x5D
            || (vk >= 0xA6 && vk <= 0xB7) || vk == 0x6F || vk == 0x90;
    }

    static void Button(string b, string a)
    {
        uint down = 0x02, up = 0x04;
        if (b == "right") { down = 0x08; up = 0x10; }
        else if (b == "middle") { down = 0x20; up = 0x40; }
        List<INPUT> l = new List<INPUT>();
        if (a == "down") l.Add(Mouse(down, 0, 0, 0));
        else if (a == "up") l.Add(Mouse(up, 0, 0, 0));
        else
        {
            int n = a == "dbl" ? 2 : 1;
            for (int k = 0; k < n; k++) { l.Add(Mouse(down, 0, 0, 0)); l.Add(Mouse(up, 0, 0, 0)); }
        }
        Send(l);
    }

    static void Combo(string spec)
    {
        List<ushort> vks = new List<ushort>();
        foreach (string s in spec.Split(','))
        {
            int v;
            if (int.TryParse(s, out v) && v > 0 && v < 255) vks.Add((ushort)v);
        }
        List<INPUT> l = new List<INPUT>();
        foreach (ushort vk in vks) l.Add(Key(vk, 0, IsExtended(vk) ? KEYEVENTF_EXTENDEDKEY : 0));
        for (int i = vks.Count - 1; i >= 0; i--)
            l.Add(Key(vks[i], 0, KEYEVENTF_KEYUP | (IsExtended(vks[i]) ? KEYEVENTF_EXTENDEDKEY : 0)));
        Send(l);
    }

    static void TypeText(string s)
    {
        List<INPUT> l = new List<INPUT>();
        foreach (char c in s)
        {
            if (c == '\r') continue;
            if (c == '\n' || c == '\t')
            {
                ushort vk = (ushort)(c == '\n' ? 0x0D : 0x09);
                l.Add(Key(vk, 0, 0));
                l.Add(Key(vk, 0, KEYEVENTF_KEYUP));
                continue;
            }
            l.Add(Key(0, c, KEYEVENTF_UNICODE));
            l.Add(Key(0, c, KEYEVENTF_UNICODE | KEYEVENTF_KEYUP));
            if (l.Count >= 200) { Send(l); l.Clear(); Thread.Sleep(5); }
        }
        Send(l);
    }

    static void ClipSet(string s)
    {
        for (int i = 0; i < 10; i++)
        {
            try
            {
                if (s.Length == 0) System.Windows.Forms.Clipboard.Clear();
                else System.Windows.Forms.Clipboard.SetText(s);
                return;
            }
            catch (ExternalException) { Thread.Sleep(50); }
        }
    }

    static string ClipGet()
    {
        for (int i = 0; i < 10; i++)
        {
            try
            {
                return System.Windows.Forms.Clipboard.ContainsText() ? System.Windows.Forms.Clipboard.GetText() : "";
            }
            catch (ExternalException) { Thread.Sleep(50); }
        }
        return "";
    }

    static string Dec(string b64) { return Encoding.UTF8.GetString(Convert.FromBase64String(b64)); }
    static string Enc(string s) { return Convert.ToBase64String(Encoding.UTF8.GetBytes(s)); }

    // One command per line, fields separated by tabs. Returns a reply line or null.
    public static string Run(string line)
    {
        string[] p = line.Split('\t');
        switch (p[0])
        {
            case "move":
                Send(new List<INPUT> { Mouse(MOUSEEVENTF_MOVE, int.Parse(p[1]), int.Parse(p[2]), 0) });
                break;
            case "btn":
                Button(p[1], p[2]);
                break;
            case "scroll":
                int v = int.Parse(p[1]), h = int.Parse(p[2]);
                List<INPUT> l = new List<INPUT>();
                if (v != 0) l.Add(Mouse(MOUSEEVENTF_WHEEL, 0, 0, v));
                if (h != 0) l.Add(Mouse(MOUSEEVENTF_HWHEEL, 0, 0, h));
                Send(l);
                break;
            case "keys":
                Combo(p[1]);
                break;
            case "text":
                TypeText(Dec(p[1]));
                break;
            case "clipset":
                ClipSet(Dec(p[1]));
                break;
            case "clipget":
                return "CLIP\t" + Enc(ClipGet());
            case "lock":
                LockWorkStation();
                break;
            case "open":
                System.Diagnostics.Process.Start(Dec(p[1]));
                break;
        }
        return null;
    }
}
