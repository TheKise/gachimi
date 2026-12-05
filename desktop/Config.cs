using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace PhoneLink;

sealed class Config
{
    public string Pin { get; set; } = "";
    public int Port { get; set; } = 8765;

    public static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PhoneLink");
    static string FilePath => Path.Combine(Dir, "config.json");
    public static string UploadDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "Gachimi");
    public const int DiscoveryPort = 8766;

    public static Config Load()
    {
        Config? c = null;
        try { c = JsonSerializer.Deserialize<Config>(File.ReadAllText(FilePath)); } catch { }
        c ??= new Config();
        if (!Regex.IsMatch(c.Pin ?? "", @"^\d{6}$")) { c.Pin = NewPin(); c.Save(); }
        return c;
    }

    public void Save()
    {
        Directory.CreateDirectory(Dir);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }

    public static string NewPin() => RandomNumberGenerator.GetInt32(100000, 1000000).ToString();

    // ----- Khởi động cùng Windows -----
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public static bool AutoStart
    {
        get { using var k = Registry.CurrentUser.OpenSubKey(RunKey); return k?.GetValue("Gachimi") != null; }
        set
        {
            using var k = Registry.CurrentUser.OpenSubKey(RunKey, true)!;
            if (value) k.SetValue("Gachimi", $"\"{Environment.ProcessPath}\" --minimized");
            else k.DeleteValue("Gachimi", false);
            k.DeleteValue("PhoneLink", false); // tên cũ
        }
    }
}

static class Net
{
    static readonly Regex Virtual = new("vEthernet|VMware|VirtualBox|Hyper-V|WSL|VPN|Radmin|Tailscale|ZeroTier|Hamachi|Loopback", RegexOptions.IgnoreCase);

    /// <summary>Địa chỉ IPv4 trong mạng LAN, Wi-Fi xếp đầu, mạng ảo/VPN xếp cuối.</summary>
    public static List<(string Name, string Ip)> LanAddresses()
    {
        var list = new List<(string Name, string Ip, int Score)>();
        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
            int score = ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ? 0 : Virtual.IsMatch(ni.Name + ni.Description) ? 2 : 1;
            foreach (var ua in ni.GetIPProperties().UnicastAddresses)
            {
                if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                var ip = ua.Address.ToString();
                if (ip.StartsWith("169.254.")) continue;
                list.Add((ni.Name, ip, score));
            }
        }
        return list.OrderBy(x => x.Score).Select(x => (x.Name, x.Ip)).ToList();
    }
}
