using System.Drawing.Drawing2D;

namespace PhoneLink;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        if (args.Length == 2 && args[0] == "--write-icon") { AppIcon.WriteIco(args[1]); return; }
        bool minimized = args.Contains("--minimized");
        bool updated = args.Contains("--updated");
        bool setupAdmin = args.Contains("--elevate-setup");
        bool elevated = Elevation.IsElevated;

        // Chế độ Admin đã bật: mở lại chính mình qua tác vụ quyền cao (không hỏi UAC)
        if (!elevated && !setupAdmin && !updated && Config.Load().Admin && Elevation.RunTask(minimized)) return;

        Mutex mutex;
        bool first;
        try { mutex = new Mutex(true, MutexName, out first); }
        catch (UnauthorizedAccessException) { return; } // bản quyền Admin đang chạy
        using var _m = mutex;

        if (!first && (updated || setupAdmin))
        {
            // Vừa cập nhật / vừa bật chế độ Admin: chờ bản cũ thoát hẳn
            try { first = mutex.WaitOne(TimeSpan.FromSeconds(20)); } catch (AbandonedMutexException) { first = true; }
        }
        if (!first)
        {
            // Đã chạy rồi → bảo bản đang chạy mở cửa sổ
            if (EventWaitHandle.TryOpenExisting(ShowEventName, out var ev)) { ev.Set(); ev.Dispose(); }
            else MessageBox.Show("Gachimi đang chạy rồi — xem biểu tượng ở khay hệ thống (góc dưới bên phải).", "Gachimi");
            return;
        }
        ApplicationConfiguration.Initialize();
        Application.Run(new TrayContext(minimized && !setupAdmin, updated, setupAdmin));
    }

    public const string MutexName = "PhoneLink.Desktop.SingleInstance";
    public const string ShowEventName = "PhoneLink.Desktop.Show";
}

/// <summary>Biểu tượng khay hệ thống + vòng đời app.</summary>
sealed class TrayContext : ApplicationContext
{
    readonly NotifyIcon _tray;
    readonly MainForm _form;
    readonly Server _server;
    Action? _balloonClick;

    readonly System.Windows.Forms.Timer _updateTimer = new();
    readonly Config _cfg;
    bool _updating;
    Updater.Release? _notified;
    Updater.Release? _pendingAuto; // bản mới chờ cài khi không còn điện thoại nào kết nối

    public TrayContext(bool minimized, bool updated, bool setupAdmin)
    {
        Updater.CleanupOld();
        var cfg = _cfg = Config.Load();
        _server = new Server(cfg);
        _form = new MainForm(cfg, _server);
        _ = _form.Handle; // tạo handle để nhận sự kiện từ luồng khác

        // Lần mở Gachimi thứ hai → hiện cửa sổ của bản đang chạy
        var showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, Program.ShowEventName);
        new Thread(() => { while (showEvent.WaitOne()) _form.BeginInvoke(ShowForm); }) { IsBackground = true }.Start();

        if (setupAdmin)
        {
            cfg.Admin = Elevation.IsElevated && Elevation.CreateTasks();
            cfg.Save();
        }
        _form.AdminToggleRequested += ToggleAdmin;
        _server.ClientsChanged += () => _form.BeginInvoke(() =>
        {
            if (_pendingAuto != null && _server.Clients.IsEmpty) _ = InstallSilentAsync(_pendingAuto);
        });

        var menu = new ContextMenuStrip();
        menu.Items.Add("Mở Gachimi", null, (_, _) => ShowForm());
        menu.Items.Add("Mở thư mục file nhận", null, (_, _) => PhoneLink.MainForm.OpenUploadFolder());
        menu.Items.Add("Kiểm tra cập nhật", null, (_, _) => _ = CheckUpdateAsync(true));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Thoát", null, (_, _) => Quit());

        _tray = new NotifyIcon { Icon = AppIcon.Create(32), Text = "Gachimi", Visible = true, ContextMenuStrip = menu };
        _tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) ShowForm(); };
        _tray.BalloonTipClicked += (_, _) => (_balloonClick ?? ShowForm)();

        _server.ChatReceived += (from, text) => _form.BeginInvoke(() =>
        {
            if (!_form.Visible || !_form.ContainsFocus) Balloon($"💬 {from}", text, ShowForm);
        });
        _server.FileReceived += (name, _) => _form.BeginInvoke(() => Balloon("Đã nhận file", name, PhoneLink.MainForm.OpenUploadFolder));

        try
        {
            _server.StartAsync().GetAwaiter().GetResult();
        }
        catch (Exception e)
        {
            MessageBox.Show($"Không mở được cổng {cfg.Port}. Có thể Gachimi (bản cũ) đang chạy ở cửa sổ khác.\n\n{e.Message}", "Gachimi", MessageBoxButtons.OK, MessageBoxIcon.Error);
            _tray.Visible = false;
            Environment.Exit(1);
        }

        _form.CheckUpdateRequested += () => _ = CheckUpdateAsync(true);

        // Tự kiểm tra bản mới: 20 giây sau khi mở, sau đó 12 tiếng/lần
        _updateTimer.Interval = 20_000;
        _updateTimer.Tick += (_, _) => { _updateTimer.Interval = 12 * 60 * 60 * 1000; _ = CheckUpdateAsync(false); };
        _updateTimer.Start();

        if (setupAdmin)
        {
            ShowForm();
            if (cfg.Admin) Balloon("🛡 Đã bật chế độ Admin", "Giờ điện thoại điều khiển được cả game chạy quyền Admin.", ShowForm);
            else MessageBox.Show("Không bật được chế độ Admin (không tạo được tác vụ trong Task Scheduler).", "Gachimi", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        else if (updated) Balloon("🐱 Đã cập nhật Gachimi", $"Đang chạy bản {Updater.CurrentText}.", ShowForm);
        else if (!minimized) ShowForm();
        else Balloon("Gachimi đang chạy", "Bấm vào biểu tượng để xem mã QR kết nối.", ShowForm);
    }

    void Balloon(string title, string text, Action onClick)
    {
        _balloonClick = onClick;
        _tray.ShowBalloonTip(4000, title, text.Length > 200 ? text[..200] + "…" : text, ToolTipIcon.Info);
    }

    void ShowForm()
    {
        _form.Show();
        if (_form.WindowState == FormWindowState.Minimized) _form.WindowState = FormWindowState.Normal;
        _form.Activate();
    }

    async Task CheckUpdateAsync(bool manual)
    {
        if (_updating) return;
        Updater.Release r;
        try { r = await Updater.FetchAsync(); }
        catch (Exception e)
        {
            if (manual) MessageBox.Show($"Không kiểm tra được cập nhật. Máy tính cần có Internet.\n\n{e.Message}", "Gachimi", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        if (!Updater.IsNewer(r))
        {
            if (manual) MessageBox.Show($"Bạn đang dùng bản mới nhất ({Updater.CurrentText}) 🐱", "Gachimi");
            return;
        }
        if (manual) { await AskInstallAsync(r); return; }
        if (_cfg.AutoUpdate)
        {
            // Tự cập nhật: cài ngay nếu không có điện thoại nào đang dùng, không thì đợi họ ngắt kết nối
            if (_server.Clients.IsEmpty) await InstallSilentAsync(r);
            else if (_pendingAuto == null)
            {
                _pendingAuto = r;
                _form.AppendLog($"Có bản mới v{r.Version} — sẽ tự cập nhật khi điện thoại ngắt kết nối.");
            }
            return;
        }
        if (_notified?.Version == r.Version) return; // đã báo bản này rồi
        _notified = r;
        _form.SetUpdateAvailable(r.Version);
        Balloon($"🐱 Có bản Gachimi mới: v{r.Version}", "Bấm vào đây để cập nhật.", () => _ = AskInstallAsync(r));
    }

    async Task InstallSilentAsync(Updater.Release r)
    {
        if (_updating) return;
        _updating = true;
        _pendingAuto = null;
        try
        {
            await Updater.InstallAsync(r, s => _form.AppendLog(s));
            Quit();
        }
        catch (Exception e)
        {
            _updating = false;
            _form.AppendLog($"Tự cập nhật không thành công: {e.Message}");
            _form.SetUpdateAvailable(r.Version);
        }
    }

    void ToggleAdmin(bool on)
    {
        if (on)
        {
            if (MessageBox.Show("Bật chế độ Admin để điện thoại điều khiển được cả game và app chạy quyền Admin (ví dụ Honkai: Star Rail).\n\n" +
                    "Windows sẽ hỏi quyền (UAC) đúng một lần. Các lần sau Gachimi tự chạy quyền Admin, không hỏi lại.",
                    "Chế độ Admin", MessageBoxButtons.OKCancel, MessageBoxIcon.Information) != DialogResult.OK) { _form.SetAdminChecked(false); return; }
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!, "--elevate-setup")
                    { UseShellExecute = true, Verb = "runas" });
                Quit(); // bản quyền Admin sẽ thay thế
            }
            catch (System.ComponentModel.Win32Exception)
            {
                _form.SetAdminChecked(false); // người dùng bấm "No" ở UAC
            }
        }
        else
        {
            if (Elevation.IsElevated) Elevation.DeleteTasks();
            _cfg.Admin = false;
            _cfg.Save();
            MessageBox.Show("Đã tắt chế độ Admin. Từ lần mở sau Gachimi chạy quyền thường.", "Gachimi");
        }
    }

    async Task AskInstallAsync(Updater.Release r)
    {
        if (_updating) return;
        var notes = r.Notes.Replace("*", "").Replace("`", "").Trim();
        if (notes.Length > 600) notes = notes[..600] + "…";
        if (MessageBox.Show($"Có bản mới v{r.Version} (đang dùng {Updater.CurrentText}).\n\n{notes}\n\nCập nhật ngay? Gachimi sẽ tự khởi động lại, mã PIN giữ nguyên.",
                "Cập nhật Gachimi", MessageBoxButtons.YesNo, MessageBoxIcon.Information) != DialogResult.Yes) return;
        _updating = true;
        try
        {
            await Updater.InstallAsync(r, s => _form.AppendLog(s));
            Quit();
        }
        catch (Exception e)
        {
            _updating = false;
            MessageBox.Show($"Cập nhật không thành công:\n{e.Message}\n\nBạn có thể tải thủ công ở trang:\n{r.Page}", "Gachimi", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    void Quit()
    {
        _tray.Visible = false;
        _form.AllowClose = true;
        try { _server.StopAsync().Wait(1500); } catch { }
        Environment.Exit(0);
    }
}

static class AppIcon
{
    /// <summary>Vẽ biểu tượng: mèo cam "hachimi" thè lưỡi trên nền vàng (cùng hình với icon Android).</summary>
    public static Bitmap Draw(int size)
    {
        var bmp = new Bitmap(size, size);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        using (var bg = new SolidBrush(Color.FromArgb(255, 224, 122)))
        using (var path = RoundRect(new RectangleF(0, 0, size, size), size * 0.22f))
            g.FillPath(bg, path);

        // Toạ độ theo khung 108 của icon Android, lấy vùng x 20..88, y 24..92
        g.ScaleTransform(size / 68f, size / 68f);
        g.TranslateTransform(-20, -24);

        var outline = Color.FromArgb(90, 58, 34);
        var orange = Color.FromArgb(255, 159, 67);
        var pink = Color.FromArgb(255, 143, 163);
        var tonguePink = Color.FromArgb(255, 111, 138);
        using var pOutline = new Pen(outline, 2f) { LineJoin = LineJoin.Round };
        using var bOrange = new SolidBrush(orange);

        // tai
        foreach (var ear in new[] { new PointF[] { new(32, 52), new(35, 30), new(50, 43) }, new PointF[] { new(76, 52), new(73, 30), new(58, 43) } })
        { g.FillPolygon(bOrange, ear); g.DrawPolygon(pOutline, ear); }
        using (var b = new SolidBrush(pink))
        {
            g.FillPolygon(b, new PointF[] { new(36, 47), new(37.5f, 35.5f), new(46, 43) });
            g.FillPolygon(b, new PointF[] { new(72, 47), new(70.5f, 35.5f), new(62, 43) });
        }
        // đầu
        g.FillEllipse(bOrange, 27, 41, 54, 42);
        g.DrawEllipse(pOutline, 27, 41, 54, 42);
        // vằn trán
        using (var p = new Pen(Color.FromArgb(224, 122, 31), 2.4f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
        { g.DrawLine(p, 50, 43.5f, 50, 48.5f); g.DrawLine(p, 54, 42.5f, 54, 49); g.DrawLine(p, 58, 43.5f, 58, 48.5f); }
        // má hồng
        using (var b = new SolidBrush(Color.FromArgb(153, 255, 111, 138)))
        { g.FillEllipse(b, 31.5f, 65, 9, 6); g.FillEllipse(b, 67.5f, 65, 9, 6); }
        // mắt
        using (var b = new SolidBrush(Color.FromArgb(43, 27, 16)))
        { g.FillEllipse(b, 37.5f, 53.5f, 11, 11); g.FillEllipse(b, 59.5f, 53.5f, 11, 11); }
        g.FillEllipse(Brushes.White, 42.5f, 55, 4, 4);
        g.FillEllipse(Brushes.White, 64.5f, 55, 4, 4);
        // lưỡi
        using (var b = new SolidBrush(tonguePink))
        using (var tongue = new GraphicsPath())
        using (var p = new Pen(outline, 1f))
        {
            tongue.AddLine(54.8f, 68.6f, 59.2f, 68.6f);
            tongue.AddLine(59.2f, 68.6f, 59.2f, 71.2f);
            tongue.AddArc(54.8f, 69f, 4.4f, 4.4f, 0, 180);
            tongue.CloseFigure();
            g.FillPath(b, tongue); g.DrawPath(p, tongue);
            // mũi
            g.FillPolygon(b, new PointF[] { new(51.8f, 63.6f), new(56.2f, 63.6f), new(54, 66.2f) });
        }
        // miệng ω
        using (var p = new Pen(outline, 1.6f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
        {
            g.DrawBezier(p, 48, 67, 50, 69.3f, 52, 69.3f, 54, 67);
            g.DrawBezier(p, 54, 67, 56, 69.3f, 58, 69.3f, 60, 67);
        }
        // râu
        using (var p = new Pen(outline, 1.4f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
        {
            g.DrawLine(p, 23, 63.5f, 32, 64.5f); g.DrawLine(p, 23, 69.5f, 32, 68.5f);
            g.DrawLine(p, 85, 63.5f, 76, 64.5f); g.DrawLine(p, 85, 69.5f, 76, 68.5f);
        }
        return bmp;
    }

    /// <summary>Ghi file .ico (ảnh PNG 256px bên trong) cho file exe.</summary>
    public static void WriteIco(string path)
    {
        using var bmp = Draw(256);
        using var ms = new MemoryStream();
        bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
        var png = ms.ToArray();
        using var w = new BinaryWriter(File.Create(path));
        w.Write((short)0); w.Write((short)1); w.Write((short)1);       // header: 1 ảnh
        w.Write((byte)0); w.Write((byte)0); w.Write((byte)0); w.Write((byte)0); // 256x256
        w.Write((short)1); w.Write((short)32); w.Write(png.Length); w.Write(22);
        w.Write(png);
    }

    public static Icon Create(int size)
    {
        using var bmp = Draw(size);
        return Icon.FromHandle(bmp.GetHicon());
    }

    static GraphicsPath RoundRect(RectangleF r, float rad)
    {
        var p = new GraphicsPath();
        float d = rad * 2;
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }
}
