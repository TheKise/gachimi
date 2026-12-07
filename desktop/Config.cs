using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace PhoneLink;

sealed class TrustedDevice
{
    public string Name { get; set; } = "";
    public string TokenHash { get; set; } = "";
    public DateTime Added { get; set; }
}

sealed class Config
{
    public string Pin { get; set; } = "";
    public int Port { get; set; } = 8765;
    /// <summary>Mã định danh cố định của máy tính — điện thoại dùng để nhận ra máy kể cả khi IP đổi.</summary>
    public string Id { get; set; } = "";
    /// <summary>Thiết bị quen: đã nhập PIN đúng một lần, lần sau tự kết nối bằng mã riêng.</summary>
    public List<TrustedDevice> Devices { get; set; } = [];
    /// <summary>Chạy với quyền Admin (để điều khiển game/app chạy quyền Admin).</summary>
    public bool Admin { get; set; }
    public bool AutoUpdate { get; set; } = true;

    readonly object _lock = new();

    static string Hash(string token) => Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(token)));

    /// <summary>Tạo mã riêng cho một thiết bị quen. Chỉ lưu bản băm.</summary>
    public string AddDevice(string name)
    {
        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        lock (_lock)
        {
            Devices.RemoveAll(d => d.Name == name && name != "Điện thoại" && name != "Thiết bị khác"); // thay thiết bị cũ cùng tên
            Devices.Add(new TrustedDevice { Name = name, TokenHash = Hash(token), Added = DateTime.Now });
            Save();
        }
        return token;
    }

    public TrustedDevice? FindDevice(string? token)
    {
        if (string.IsNullOrEmpty(token) || token.Length < 30) return null;
        var h = Hash(token);
        lock (_lock) return Devices.FirstOrDefault(d => CryptographicOperations.FixedTimeEquals(
            System.Text.Encoding.ASCII.GetBytes(d.TokenHash), System.Text.Encoding.ASCII.GetBytes(h)));
    }

    public void ForgetDevices()
    {
        lock (_lock) { Devices.Clear(); Save(); }
    }

    public static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PhoneLink");
    static string FilePath => Path.Combine(Dir, "config.json");
    public static string UploadDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "Gachimi");
    public const int DiscoveryPort = 8766;

    public static Config Load()
    {
        Config? c = null;
        try { c = JsonSerializer.Deserialize<Config>(File.ReadAllText(FilePath)); } catch { }
        c ??= new Config();
        bool dirty = false;
        if (!Regex.IsMatch(c.Pin ?? "", @"^\d{6}$")) { c.Pin = NewPin(); dirty = true; }
        if (string.IsNullOrEmpty(c.Id)) { c.Id = Guid.NewGuid().ToString("N"); dirty = true; }
        c.Devices ??= [];
        if (dirty) c.Save();
        return c;
    }

    public void Save()
    {
        lock (_lock)
        {
            Directory.CreateDirectory(Dir);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(tmp, FilePath, true);
        }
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
