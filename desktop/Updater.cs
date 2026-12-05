using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;

namespace PhoneLink;

/// <summary>Kiểm tra và cài bản mới từ GitHub Releases.</summary>
static class Updater
{
    const string Api = "https://api.github.com/repos/TheKise/gachimi/releases/latest";

    public record Release(Version Version, string Notes, string? ExeUrl, string? ApkUrl, string Page);

    static readonly HttpClient Http = CreateHttp();

    static HttpClient CreateHttp()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("Gachimi-Windows");
        return h;
    }

    public static Version Current
    {
        get
        {
            var v = typeof(Updater).Assembly.GetName().Version ?? new Version(0, 0, 0);
            return new Version(v.Major, v.Minor, Math.Max(v.Build, 0));
        }
    }

    public static string CurrentText => $"v{Current}";

    static Version Parse(string tag)
    {
        var parts = tag.TrimStart('v', 'V').Split('.', '-').Select(p => int.TryParse(p, out var n) ? n : 0).ToList();
        while (parts.Count < 3) parts.Add(0);
        return new Version(parts[0], parts[1], parts[2]);
    }

    public static async Task<Release> FetchAsync()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var req = new HttpRequestMessage(HttpMethod.Get, Api);
        req.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var resp = await Http.SendAsync(req, cts.Token);
        resp.EnsureSuccessStatusCode();
        var j = await resp.Content.ReadFromJsonAsync<JsonElement>(cts.Token);
        string? exe = null, apk = null;
        if (j.TryGetProperty("assets", out var assets))
            foreach (var a in assets.EnumerateArray())
            {
                var name = a.GetProperty("name").GetString() ?? "";
                var url = a.GetProperty("browser_download_url").GetString();
                if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) exe ??= url;
                else if (name.EndsWith(".apk", StringComparison.OrdinalIgnoreCase)) apk ??= url;
            }
        return new Release(
            Parse(j.GetProperty("tag_name").GetString() ?? "0"),
            j.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "",
            exe, apk,
            j.TryGetProperty("html_url", out var h) ? h.GetString() ?? "" : "");
    }

    public static bool IsNewer(Release r) => r.Version > Current;

    /// <summary>
    /// Tải exe mới (và apk cho điện thoại) về cạnh exe đang chạy, đổi tên exe cũ thành .old
    /// (Windows cho đổi tên file đang chạy), rồi khởi động bản mới. Người gọi phải thoát app ngay sau đó.
    /// </summary>
    public static async Task InstallAsync(Release r, Action<string> progress)
    {
        var exe = Environment.ProcessPath ?? throw new InvalidOperationException("Không xác định được vị trí app");
        if (r.ExeUrl == null) throw new InvalidOperationException("Bản phát hành không có file .exe");
        var dir = Path.GetDirectoryName(exe)!;

        progress("Đang tải Gachimi.exe…");
        var newExe = exe + ".new";
        await DownloadAsync(r.ExeUrl, newExe);

        if (r.ApkUrl != null)
        {
            progress("Đang tải Gachimi.apk…");
            var apk = Path.Combine(dir, "Gachimi.apk");
            try { await DownloadAsync(r.ApkUrl, apk + ".new"); File.Move(apk + ".new", apk, true); }
            catch { /* apk chỉ để điện thoại tải qua Wi-Fi — lỗi thì bỏ qua */ }
        }

        progress("Đang cài…");
        File.Move(exe, exe + ".old", true);
        File.Move(newExe, exe);
        Process.Start(new ProcessStartInfo(exe, "--updated") { UseShellExecute = false, WorkingDirectory = dir });
    }

    static async Task DownloadAsync(string url, string path)
    {
        using var resp = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
        resp.EnsureSuccessStatusCode();
        await using var f = File.Create(path);
        await resp.Content.CopyToAsync(f);
    }

    /// <summary>Xoá exe cũ còn sót sau khi cập nhật.</summary>
    public static void CleanupOld()
    {
        var old = (Environment.ProcessPath ?? "") + ".old";
        Task.Run(async () =>
        {
            for (int i = 0; i < 10 && File.Exists(old); i++)
            {
                try { File.Delete(old); } catch { await Task.Delay(1000); }
            }
        });
    }
}
