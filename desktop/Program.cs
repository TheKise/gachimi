using System.Drawing.Drawing2D;

namespace PhoneLink;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        if (args.Length == 2 && args[0] == "--write-icon") { AppIcon.WriteIco(args[1]); return; }
        using var mutex = new Mutex(true, "PhoneLink.Desktop.SingleInstance", out bool first);
        if (!first)
        {
            MessageBox.Show("PhoneLink đang chạy rồi — xem biểu tượng ở khay hệ thống (góc dưới bên phải).", "PhoneLink");
            return;
        }
        ApplicationConfiguration.Initialize();
        Application.Run(new TrayContext(args.Contains("--minimized")));
    }
}

/// <summary>Biểu tượng khay hệ thống + vòng đời app.</summary>
sealed class TrayContext : ApplicationContext
{
    readonly NotifyIcon _tray;
    readonly MainForm _form;
    readonly Server _server;
    Action? _balloonClick;

    public TrayContext(bool minimized)
    {
        var cfg = Config.Load();
        _server = new Server(cfg);
        _form = new MainForm(cfg, _server);
        _ = _form.Handle; // tạo handle để nhận sự kiện từ luồng khác

        var menu = new ContextMenuStrip();
        menu.Items.Add("Mở PhoneLink", null, (_, _) => ShowForm());
        menu.Items.Add("Mở thư mục file nhận", null, (_, _) => PhoneLink.MainForm.OpenUploadFolder());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Thoát", null, (_, _) => Quit());

        _tray = new NotifyIcon { Icon = AppIcon.Create(32), Text = "PhoneLink", Visible = true, ContextMenuStrip = menu };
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
            MessageBox.Show($"Không mở được cổng {cfg.Port}. Có thể PhoneLink (bản cũ) đang chạy ở cửa sổ khác.\n\n{e.Message}", "PhoneLink", MessageBoxButtons.OK, MessageBoxIcon.Error);
            _tray.Visible = false;
            Environment.Exit(1);
        }

        if (!minimized) ShowForm();
        else Balloon("PhoneLink đang chạy", "Bấm vào biểu tượng để xem mã QR kết nối.", ShowForm);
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
    /// <summary>Vẽ biểu tượng: điện thoại + mũi tên trên nền xanh.</summary>
    public static Bitmap Draw(int size)
    {
        var bmp = new Bitmap(size, size);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float s = size / 32f;
        using (var bg = new SolidBrush(Color.FromArgb(79, 140, 255)))
        using (var path = RoundRect(new RectangleF(0, 0, size, size), 7 * s))
            g.FillPath(bg, path);
        using var white = new SolidBrush(Color.White);
        using var blue = new SolidBrush(Color.FromArgb(79, 140, 255));
        using (var phone = RoundRect(new RectangleF(5 * s, 6 * s, 11 * s, 20 * s), 2.5f * s)) g.FillPath(white, phone);
        g.FillRectangle(blue, 7 * s, 9 * s, 7 * s, 13 * s);
        using var pen = new Pen(Color.White, 2.4f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawLine(pen, 19 * s, 12 * s, 27 * s, 12 * s);
        g.DrawLine(pen, 24 * s, 9 * s, 27 * s, 12 * s);
        g.DrawLine(pen, 19 * s, 20 * s, 27 * s, 20 * s);
        g.DrawLine(pen, 19 * s, 20 * s, 22 * s, 23 * s);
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
