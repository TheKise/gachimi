using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace PhoneLink;

sealed class Client(string name, string ip, WebSocket socket)
{
    public string Name { get; } = name;
    public string Ip { get; } = ip;
    public WebSocket Socket { get; } = socket;
    /// <summary>Đang mở tab "Cửa sổ" → nhận danh sách cửa sổ theo thời gian thực.</summary>
    public volatile bool WatchWindows;
    public string? LastWindows;
    readonly SemaphoreSlim _lock = new(1, 1);

    public Task SendAsync(object obj) => SendBytesAsync(JsonSerializer.SerializeToUtf8Bytes(obj));
    public Task SendRawAsync(string json) => SendBytesAsync(Encoding.UTF8.GetBytes(json));

    async Task SendBytesAsync(byte[] data)
    {
        await _lock.WaitAsync();
        try { if (Socket.State == WebSocketState.Open) await Socket.SendAsync(data, WebSocketMessageType.Text, true, CancellationToken.None); }
        catch { }
        finally { _lock.Release(); }
    }
}

/// <summary>HTTP + WebSocket server cho điện thoại, và dịch vụ dò tìm qua UDP.</summary>
sealed class Server(Config cfg)
{
    public const string PcName = "Máy tính";
    public readonly ConcurrentDictionary<Client, byte> Clients = new();
    public event Action? ClientsChanged;
    public event Action<string, string>? ChatReceived;      // from, text
    public event Action<string, string>? FileReceived;      // name, path
    public event Action<string>? Log;
    public event Action? DevicesChanged;

    WebApplication? _app;
    readonly ConcurrentDictionary<string, (int N, DateTime Until)> _fails = new();
    CancellationTokenSource _cts = new();

    public static string ApkPath => Path.Combine(AppContext.BaseDirectory, "Gachimi.apk");

    // ---------- Mã PIN ----------
    bool PinOk(IPAddress? ip, string? given)
    {
        var key = ip?.ToString() ?? "?";
        var now = DateTime.UtcNow;
        _fails.TryGetValue(key, out var f);
        if (f.Until > now) return false;
        // Thiết bị quen: dùng mã riêng thay cho PIN
        if (cfg.FindDevice(given) != null) { _fails.TryRemove(key, out _); return true; }
        var a = Encoding.UTF8.GetBytes(given ?? "");
        var b = Encoding.UTF8.GetBytes(cfg.Pin);
        if (CryptographicOperations.FixedTimeEquals(a, b)) { _fails.TryRemove(key, out _); return true; }
        int n = (f.Until != default && f.Until <= now ? 0 : f.N) + 1;
        _fails[key] = (n, n >= 8 ? now.AddMinutes(10) : default);
        if (n >= 8) Log?.Invoke($"Chặn {key} 10 phút vì nhập sai PIN quá nhiều lần.");
        return false;
    }

    public void DisconnectAll()
    {
        foreach (var c in Clients.Keys)
            try { c.Socket.Abort(); } catch { }
    }

    // ---------- Khởi động ----------
    public async Task StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(o =>
        {
            o.ListenAnyIP(cfg.Port);
            o.Limits.MaxRequestBodySize = null; // cho phép file lớn
        });
        var app = builder.Build();
        app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(20) });

        app.MapGet("/", async ctx =>
        {
            ctx.Response.ContentType = "text/html; charset=utf-8";
            ctx.Response.Headers.CacheControl = "no-cache";
            using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("index.html")!;
            await s.CopyToAsync(ctx.Response.Body);
        });

        app.MapGet("/api/check", ctx =>
        {
            bool ok = PinOk(ctx.Connection.RemoteIpAddress, ctx.Request.Headers["x-pin"]);
            ctx.Response.StatusCode = ok ? 200 : 401;
            return ctx.Response.WriteAsJsonAsync(new { ok, name = Environment.MachineName, app = "PhoneLink", id = cfg.Id });
        });

        // Ghép thiết bị quen: nhập PIN đúng một lần → nhận mã riêng để tự kết nối các lần sau
        app.MapPost("/api/pair", ctx =>
        {
            var ip = ctx.Connection.RemoteIpAddress;
            if (!PinOk(ip, ctx.Request.Headers["x-pin"])) { ctx.Response.StatusCode = 401; return Task.CompletedTask; }
            string name = ctx.Request.Query["name"].ToString().Trim();
            if (name.Length is 0 or > 40)
                name = Regex.IsMatch(ctx.Request.Headers.UserAgent.ToString(), "Android|iPhone|iPad|Mobile") ? "Điện thoại" : "Thiết bị khác";
            var token = cfg.AddDevice(name);
            Log?.Invoke($"Đã lưu thiết bị quen: {name}");
            DevicesChanged?.Invoke();
            return ctx.Response.WriteAsJsonAsync(new { ok = true, token, id = cfg.Id, name = Environment.MachineName });
        });

        app.MapGet("/api/info", ctx =>
        {
            if (ctx.Connection.RemoteIpAddress is not { } ip || !IPAddress.IsLoopback(ip)) { ctx.Response.StatusCode = 403; return Task.CompletedTask; }
            var urls = Net.LanAddresses().Select(a => $"http://{a.Ip}:{cfg.Port}/?pin={cfg.Pin}").ToArray();
            return ctx.Response.WriteAsJsonAsync(new { ok = true, pin = cfg.Pin, host = Environment.MachineName, urls });
        });

        app.MapGet("/app.apk", async ctx =>
        {
            if (!File.Exists(ApkPath)) { ctx.Response.StatusCode = 404; await ctx.Response.WriteAsync("Chưa có file APK"); return; }
            ctx.Response.ContentType = "application/vnd.android.package-archive";
            ctx.Response.Headers.ContentDisposition = "attachment; filename=\"Gachimi.apk\"";
            await ctx.Response.SendFileAsync(ApkPath);
        });

        app.MapPost("/upload", UploadAsync);

        // Biểu tượng app cho danh sách cửa sổ
        app.MapGet("/api/icon", async ctx =>
        {
            if (!PinOk(ctx.Connection.RemoteIpAddress, ctx.Request.Query["pin"])) { ctx.Response.StatusCode = 401; return; }
            var png = WindowList.IconPng(ctx.Request.Query["k"].ToString());
            if (png == null) { ctx.Response.StatusCode = 404; return; }
            ctx.Response.ContentType = "image/png";
            ctx.Response.Headers.CacheControl = "max-age=86400";
            await ctx.Response.Body.WriteAsync(png);
        });

        // Lệnh nhanh qua HTTP (dùng cho nút "Chia sẻ" của app Android)
        app.MapPost("/api/cmd", async ctx =>
        {
            if (!PinOk(ctx.Connection.RemoteIpAddress, ctx.Request.Headers["x-pin"])) { ctx.Response.StatusCode = 401; return; }
            using var doc = await JsonDocument.ParseAsync(ctx.Request.Body);
            if (Str(doc.RootElement, "t") is not ("open" or "clip_set" or "text" or "chat" or "keys")) { ctx.Response.StatusCode = 400; return; }
            string from = ctx.Request.Query["name"].ToString().Trim();
            await HandleAsync(null, doc.RootElement, from.Length is > 0 and <= 40 ? from : "Điện thoại");
            await ctx.Response.WriteAsJsonAsync(new { ok = true });
        });
        app.Map("/ws", WebSocketAsync);

        await app.StartAsync();
        _app = app;
        _ = Task.Run(() => DiscoveryLoop(_cts.Token));
        _ = Task.Run(() => WindowsLoop(_cts.Token));
    }

    /// <summary>Gửi danh sách cửa sổ cho các điện thoại đang mở tab "Cửa sổ" mỗi khi có thay đổi.</summary>
    async Task WindowsLoop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var watchers = Clients.Keys.Where(c => c.WatchWindows).ToList();
                if (watchers.Count > 0)
                {
                    var list = WindowList.Get();
                    var json = JsonSerializer.Serialize(new { t = "windows", list });
                    foreach (var c in watchers)
                        if (c.LastWindows != json) { c.LastWindows = json; _ = c.SendRawAsync(json); }
                }
            }
            catch (Exception e) { Debug.WriteLine(e); }
            try { await Task.Delay(500, ct); } catch { }
        }
    }

    public async Task StopAsync()
    {
        _cts.Cancel();
        DisconnectAll();
        if (_app != null) { using var t = new CancellationTokenSource(1000); await _app.StopAsync(t.Token); }
    }

    // ---------- Dò tìm: điện thoại gửi gói UDP broadcast, máy tính trả lời ----------
    async Task DiscoveryLoop(CancellationToken ct)
    {
        try
        {
            using var udp = new UdpClient();
            udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            udp.Client.Bind(new IPEndPoint(IPAddress.Any, Config.DiscoveryPort));
            var reply = JsonSerializer.SerializeToUtf8Bytes(new { app = "PhoneLink", name = Environment.MachineName, port = cfg.Port, id = cfg.Id });
            while (!ct.IsCancellationRequested)
            {
                var r = await udp.ReceiveAsync(ct);
                if (Encoding.UTF8.GetString(r.Buffer) == "PHONELINK_DISCOVER_V1")
                    await udp.SendAsync(reply, r.RemoteEndPoint, ct);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { Log?.Invoke("Không bật được dò tìm tự động: " + e.Message); }
    }

    // ---------- Nhận file ----------
    static string SafeName(string? name)
    {
        var n = Path.GetFileName(name ?? "file");
        n = Regex.Replace(n, @"[<>:""/\\|?*\x00-\x1f]", "_").Trim(' ', '.');
        if (n.Length > 150) n = n[..150];
        if (n.Length == 0) n = "file";
        if (Regex.IsMatch(n, @"^(con|prn|aux|nul|com\d|lpt\d)(\.|$)", RegexOptions.IgnoreCase)) n = "_" + n;
        return n;
    }

    async Task UploadAsync(HttpContext ctx)
    {
        if (!PinOk(ctx.Connection.RemoteIpAddress, ctx.Request.Headers["x-pin"])) { ctx.Response.StatusCode = 401; return; }
        Directory.CreateDirectory(Config.UploadDir);
        var name = SafeName(ctx.Request.Query["name"]);
        var ext = Path.GetExtension(name);
        var stem = name[..^ext.Length];
        string target = Path.Combine(Config.UploadDir, name);
        for (int i = 1; File.Exists(target); i++) target = Path.Combine(Config.UploadDir, $"{stem} ({i}){ext}");
        try
        {
            await using (var fs = new FileStream(target, FileMode.CreateNew))
                await ctx.Request.Body.CopyToAsync(fs, ctx.RequestAborted);
        }
        catch (Exception e)
        {
            try { File.Delete(target); } catch { }
            if (!ctx.RequestAborted.IsCancellationRequested) { ctx.Response.StatusCode = 500; await ctx.Response.WriteAsJsonAsync(new { ok = false, error = e.Message }); }
            return;
        }
        var saved = Path.GetFileName(target);
        FileReceived?.Invoke(saved, target);
        Broadcast(new { t = "toast", s = $"Máy tính đã nhận: {saved}" });
        await ctx.Response.WriteAsJsonAsync(new { ok = true, name = saved });
    }

    // ---------- WebSocket ----------
    async Task WebSocketAsync(HttpContext ctx)
    {
        var ip = ctx.Connection.RemoteIpAddress;
        if (!ctx.WebSockets.IsWebSocketRequest || !PinOk(ip, ctx.Request.Query["pin"])) { ctx.Response.StatusCode = 401; return; }

        string ua = ctx.Request.Headers.UserAgent.ToString();
        string name = ctx.Request.Query["name"].ToString().Trim();
        if (name.Length > 40) name = name[..40];
        if (name.Length == 0)
            name = ip != null && IPAddress.IsLoopback(ip) ? PcName : Regex.IsMatch(ua, "Android|iPhone|iPad|Mobile") ? "Điện thoại" : "Thiết bị khác";

        using var ws = await ctx.WebSockets.AcceptWebSocketAsync();
        var client = new Client(name, ip?.ToString() ?? "?", ws);
        Clients[client] = 0;
        Log?.Invoke($"{client.Name} đã kết nối ({client.Ip}).");
        ClientsChanged?.Invoke();
        await client.SendAsync(new { t = "hello", host = Environment.MachineName, me = client.Name });
        BroadcastPeers();

        var buf = new byte[64 * 1024];
        using var ms = new MemoryStream();
        try
        {
            while (ws.State == WebSocketState.Open)
            {
                var r = await ws.ReceiveAsync(buf, ctx.RequestAborted);
                if (r.MessageType == WebSocketMessageType.Close) break;
                ms.Write(buf, 0, r.Count);
                if (ms.Length > 2 * 1024 * 1024) break;
                if (!r.EndOfMessage) continue;
                if (r.MessageType == WebSocketMessageType.Text)
                {
                    try
                    {
                        using var doc = JsonDocument.Parse(ms.ToArray());
                        await HandleAsync(client, doc.RootElement);
                    }
                    catch (Exception e) when (e is not WebSocketException) { Debug.WriteLine(e); }
                }
                ms.SetLength(0);
            }
        }
        catch { /* mất kết nối */ }
        finally
        {
            Clients.TryRemove(client, out _);
            Log?.Invoke($"{client.Name} đã ngắt kết nối.");
            ClientsChanged?.Invoke();
            BroadcastPeers();
        }
    }

    public void Broadcast(object obj)
    {
        foreach (var c in Clients.Keys) _ = c.SendAsync(obj);
    }

    void BroadcastPeers() => Broadcast(new { t = "peers", n = Clients.Count });

    /// <summary>Tin nhắn gửi từ cửa sổ máy tính.</summary>
    public void SendChatFromPc(string text)
    {
        Broadcast(new { t = "chat", s = text, from = PcName, time = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() });
    }

    static string? Str(JsonElement e, string n) =>
        e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    static int Int(JsonElement e, string n, int lim) =>
        e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d)
            ? (int)Math.Clamp(Math.Truncate(d), -lim, lim) : 0;

    static readonly string[] Buttons = ["left", "right", "middle"];
    static readonly string[] Actions = ["click", "dbl", "down", "up"];

    static Task Reply(Client? c, object o) => c?.SendAsync(o) ?? Task.CompletedTask;

    async Task HandleAsync(Client? c, JsonElement m, string? fromName = null)
    {
        switch (Str(m, "t"))
        {
            case "move":
                InputControl.Move(Int(m, "dx", 3000), Int(m, "dy", 3000));
                break;
            case "btn":
                if (Str(m, "b") is { } b && Buttons.Contains(b) && Str(m, "a") is { } a && Actions.Contains(a))
                    InputControl.Button(b, a);
                break;
            case "scroll":
                InputControl.Scroll(Int(m, "dy", 6000), Int(m, "dx", 6000));
                break;
            case "keys":
                if (m.TryGetProperty("vks", out var arr) && arr.ValueKind == JsonValueKind.Array)
                {
                    var vks = arr.EnumerateArray()
                        .Where(x => x.ValueKind == JsonValueKind.Number && x.TryGetInt32(out var v) && v > 0 && v < 255)
                        .Select(x => x.GetInt32()).Take(5).ToList();
                    if (vks.Count > 0) InputControl.KeyCombo(vks);
                }
                break;
            case "text":
                if (Str(m, "s") is { Length: <= 20000 } text) InputControl.TypeText(text);
                break;
            case "clip_set":
                if (Str(m, "s") is { Length: <= 500000 } clip)
                {
                    InputControl.ClipboardSet(clip);
                    await Reply(c, new { t = "toast", s = "Đã chép vào clipboard máy tính" });
                }
                break;
            case "clip_get":
                await Reply(c, new { t = "clip", s = InputControl.ClipboardGet() });
                break;
            case "open":
                if (Str(m, "url") is { Length: < 4000 } url && Regex.IsMatch(url, @"^https?://\S+$", RegexOptions.IgnoreCase))
                {
                    Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
                    await Reply(c, new { t = "toast", s = "Đã mở link trên máy tính" });
                }
                else await Reply(c, new { t = "toast", s = "Link phải bắt đầu bằng http:// hoặc https://" });
                break;
            case "sys":
                switch (Str(m, "a"))
                {
                    case "lock":
                        InputControl.Lock();
                        await Reply(c, new { t = "toast", s = "Đã khoá máy tính" });
                        break;
                    case "shutdown":
                        Process.Start(new ProcessStartInfo("shutdown", "/s /t 60") { CreateNoWindow = true, UseShellExecute = false });
                        Broadcast(new { t = "toast", s = "Máy tính sẽ tắt sau 60 giây" });
                        Log?.Invoke($"{c?.Name ?? fromName} yêu cầu tắt máy sau 60 giây.");
                        break;
                    case "cancel":
                        Process.Start(new ProcessStartInfo("shutdown", "/a") { CreateNoWindow = true, UseShellExecute = false });
                        Broadcast(new { t = "toast", s = "Đã huỷ lệnh tắt máy" });
                        break;
                }
                break;
            case "win_watch":
                if (c != null)
                {
                    c.LastWindows = null; // gửi lại ngay danh sách đầy đủ
                    c.WatchWindows = m.TryGetProperty("on", out var on) && on.ValueKind == JsonValueKind.True;
                }
                break;
            case "win":
                if (m.TryGetProperty("h", out var hv) && hv.TryGetInt64(out var hwnd) && Str(m, "a") is { } wa)
                {
                    if (!WindowList.Act(hwnd, wa)) await Reply(c, new { t = "toast", s = "Cửa sổ này không còn nữa" });
                    if (c != null) c.LastWindows = null;
                }
                break;
            case "chat":
                if (Str(m, "s") is { Length: > 0 and <= 5000 } msg && msg.Trim().Length > 0)
                {
                    var who = c?.Name ?? fromName ?? "Điện thoại";
                    Broadcast(new { t = "chat", s = msg, from = who, time = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() });
                    ChatReceived?.Invoke(who, msg);
                }
                break;
        }
    }
}
