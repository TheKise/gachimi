using System.Diagnostics;
using QRCoder;

namespace PhoneLink;

/// <summary>Cửa sổ chính: mã QR để ghép điện thoại, mã PIN, nhật ký và nhắn tin.</summary>
sealed class MainForm : Form
{
    readonly Config _cfg;
    readonly Server _server;
    readonly PictureBox _qr = new() { SizeMode = PictureBoxSizeMode.Zoom, Size = new Size(250, 250), Margin = new Padding(0, 6, 0, 6), BackColor = Color.White };
    readonly ComboBox _addr = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 270 };
    readonly Label _pin = new() { AutoSize = true, Font = new Font("Segoe UI", 20f, FontStyle.Bold), ForeColor = Color.FromArgb(40, 90, 200) };
    readonly TextBox _url = new() { ReadOnly = true, Width = 270, BorderStyle = BorderStyle.FixedSingle };
    readonly Label _status = new() { AutoSize = true, Font = new Font("Segoe UI", 10.5f, FontStyle.Bold), Margin = new Padding(3, 3, 3, 8) };
    readonly TextBox _log = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, BackColor = Color.White };
    readonly TextBox _input = new() { Dock = DockStyle.Fill, PlaceholderText = "Nhắn tin tới điện thoại…" };
    readonly CheckBox _autostart = new() { Text = "Khởi động cùng Windows", AutoSize = true };

    public bool AllowClose { get; set; }
    public event Action? CheckUpdateRequested;
    public event Action<bool>? AdminToggleRequested;
    readonly CheckBox _admin = new() { Text = "🛡 Điều khiển được game (quyền Admin)", AutoSize = true, Margin = new Padding(3, 8, 0, 0) };
    readonly CheckBox _autoUpdate = new() { Text = "Tự cập nhật", AutoSize = true, Margin = new Padding(12, 8, 0, 0) };
    readonly Label _devices = new() { AutoSize = true, ForeColor = Color.DimGray, MaximumSize = new Size(280, 0), Margin = new Padding(3, 12, 3, 3) };
    bool _suppressAdmin;
    readonly Button _update = new() { Text = "🔄 Kiểm tra cập nhật", AutoSize = true, Margin = new Padding(12, 3, 3, 3) };

    public MainForm(Config cfg, Server server)
    {
        _cfg = cfg;
        _server = server;
        Text = $"Gachimi {Updater.CurrentText}";
        Icon = AppIcon.Create(32);
        Font = new Font("Segoe UI", 10f);
        ClientSize = new Size(800, 560);
        MinimumSize = new Size(700, 520);
        StartPosition = FormStartPosition.CenterScreen;

        // ----- Cột trái: ghép điện thoại -----
        var left = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, Dock = DockStyle.Fill, Padding = new Padding(16, 12, 8, 12), AutoScroll = true };
        left.Controls.Add(new Label { Text = "Kết nối điện thoại", AutoSize = true, Font = new Font("Segoe UI", 13f, FontStyle.Bold) });
        left.Controls.Add(new Label { Text = "Quét mã bằng app Gachimi (hoặc camera)\nđiện thoại phải cùng Wi-Fi với máy tính.", AutoSize = true, ForeColor = Color.DimGray });
        left.Controls.Add(_qr);
        left.Controls.Add(new Label { Text = "Mạng:", AutoSize = true });
        left.Controls.Add(_addr);
        left.Controls.Add(_url);
        var pinRow = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 8, 0, 0) };
        pinRow.Controls.Add(new Label { Text = "Mã PIN:", AutoSize = true, Margin = new Padding(0, 12, 4, 0) });
        pinRow.Controls.Add(_pin);
        left.Controls.Add(pinRow);
        var newPin = new Button { Text = "Đổi mã PIN", AutoSize = true };
        newPin.Click += (_, _) => ChangePin();
        left.Controls.Add(newPin);
        left.Controls.Add(_devices);
        var forget = new Button { Text = "Quên tất cả thiết bị quen", AutoSize = true };
        forget.Click += (_, _) =>
        {
            if (MessageBox.Show("Quên tất cả thiết bị quen? Các điện thoại sẽ phải nhập PIN / quét mã lại.", "Gachimi", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
            _cfg.ForgetDevices();
            _server.DisconnectAll();
            RefreshDevices();
            AppendLog("Đã quên tất cả thiết bị quen.");
        };
        left.Controls.Add(forget);

        // ----- Cột phải: trạng thái, nhật ký, nhắn tin -----
        var right = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(8, 12, 16, 12) };
        right.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        right.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        right.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        right.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        right.Controls.Add(_status, 0, 0);
        right.Controls.Add(_log, 0, 1);

        var chatRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, AutoSize = true, Margin = new Padding(0, 6, 0, 6) };
        chatRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        chatRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var send = new Button { Text = "Gửi", AutoSize = true };
        chatRow.Controls.Add(_input, 0, 0);
        chatRow.Controls.Add(send, 1, 0);
        right.Controls.Add(chatRow, 0, 2);
        send.Click += (_, _) => SendChat();
        _input.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; SendChat(); } };

        var bottom = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
        var openFolder = new Button { Text = "📁 Mở thư mục file nhận", AutoSize = true };
        openFolder.Click += (_, _) => OpenUploadFolder();
        bottom.Controls.Add(openFolder);
        _autostart.Margin = new Padding(12, 8, 0, 0);
        _autostart.Checked = Config.AutoStart;
        _autostart.CheckedChanged += (_, _) => { try { Config.AutoStart = _autostart.Checked; } catch (Exception ex) { MessageBox.Show(ex.Message); } };
        bottom.Controls.Add(_autostart);
        _autoUpdate.Checked = _cfg.AutoUpdate;
        _autoUpdate.CheckedChanged += (_, _) => { _cfg.AutoUpdate = _autoUpdate.Checked; _cfg.Save(); };
        bottom.Controls.Add(_autoUpdate);
        _update.Click += (_, _) => CheckUpdateRequested?.Invoke();
        bottom.Controls.Add(_update);
        _admin.Checked = _cfg.Admin && Elevation.IsElevated;
        _admin.CheckedChanged += (_, _) => { if (!_suppressAdmin) AdminToggleRequested?.Invoke(_admin.Checked); };
        bottom.Controls.Add(_admin);
        bottom.SetFlowBreak(_update, true);
        right.Controls.Add(bottom, 0, 3);

        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2 };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 310));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.Controls.Add(left, 0, 0);
        root.Controls.Add(right, 1, 0);
        Controls.Add(root);

        _addr.SelectedIndexChanged += (_, _) => UpdateQr();
        VisibleChanged += (_, _) => { if (Visible) RefreshAddresses(); };

        _server.ClientsChanged += () => UI(UpdateStatus);
        _server.Log += s => UI(() => AppendLog(s));
        _server.ChatReceived += (from, text) => UI(() => AppendLog($"💬 {from}: {text}"));
        _server.FileReceived += (name, _) => UI(() => AppendLog($"📁 Đã nhận file: {name}"));

        _server.DevicesChanged += () => UI(RefreshDevices);

        _pin.Text = _cfg.Pin;
        RefreshDevices();
        RefreshAddresses();
        UpdateStatus();
        AppendLog($"Gachimi đang chạy ở cổng {_cfg.Port}. File nhận được lưu ở {Config.UploadDir}");
    }

    public void SetAdminChecked(bool on)
    {
        _suppressAdmin = true;
        _admin.Checked = on;
        _suppressAdmin = false;
    }

    void RefreshDevices()
    {
        var names = _cfg.Devices.Select(d => d.Name).ToList();
        _devices.Text = names.Count == 0
            ? "Thiết bị quen: chưa có. Điện thoại nhập PIN đúng một lần sẽ được nhớ và tự kết nối lần sau."
            : $"Thiết bị quen ({names.Count}): {string.Join(", ", names)} — tự kết nối, không cần PIN.";
    }

    void UI(Action a)
    {
        if (IsDisposed) return;
        if (InvokeRequired) BeginInvoke(a); else a();
    }

    public void RefreshAddresses()
    {
        var prev = _addr.SelectedItem as string;
        _addr.Items.Clear();
        foreach (var a in Net.LanAddresses()) _addr.Items.Add($"{a.Ip}  ({a.Name})");
        if (_addr.Items.Count == 0) { _addr.Items.Add("Không có mạng — hãy bật Wi-Fi"); }
        int i = prev != null ? _addr.Items.IndexOf(prev) : -1;
        _addr.SelectedIndex = i >= 0 ? i : 0;
    }

    string? CurrentUrl()
    {
        var item = _addr.SelectedItem as string;
        if (item == null || !char.IsDigit(item[0])) return null;
        var ip = item.Split(' ')[0];
        return $"http://{ip}:{_cfg.Port}/?pin={_cfg.Pin}";
    }

    void UpdateQr()
    {
        var url = CurrentUrl();
        _url.Text = url ?? "";
        _qr.Image?.Dispose();
        _qr.Image = null;
        if (url == null) return;
        using var gen = new QRCodeGenerator();
        using var data = gen.CreateQrCode(url, QRCodeGenerator.ECCLevel.M);
        var png = new PngByteQRCode(data).GetGraphic(10);
        _qr.Image = Image.FromStream(new MemoryStream(png));
    }

    void UpdateStatus()
    {
        var names = _server.Clients.Keys.Select(c => c.Name).ToList();
        _status.Text = names.Count == 0 ? "Chưa có thiết bị nào kết nối" : $"Đang kết nối: {string.Join(", ", names)}";
        _status.ForeColor = names.Count == 0 ? Color.DimGray : Color.FromArgb(20, 140, 70);
    }

    public void SetUpdateAvailable(Version v)
    {
        _update.Text = $"⬆ Cập nhật lên v{v}";
        _update.BackColor = Color.FromArgb(255, 224, 122);
        AppendLog($"Có bản mới v{v} — bấm nút cập nhật.");
    }

    public void AppendLog(string s)
    {
        _log.AppendText($"[{DateTime.Now:HH:mm}] {s}{Environment.NewLine}");
    }

    void SendChat()
    {
        var s = _input.Text.Trim();
        if (s.Length == 0) return;
        _server.SendChatFromPc(s);
        AppendLog($"💬 Bạn: {s}");
        _input.Clear();
    }

    void ChangePin()
    {
        if (MessageBox.Show("Tạo mã PIN mới? Điện thoại mới sẽ cần mã mới. Thiết bị quen vẫn tự kết nối (muốn chặn thì bấm \"Quên tất cả thiết bị quen\").", "Gachimi", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
        _cfg.Pin = Config.NewPin();
        _cfg.Save();
        _pin.Text = _cfg.Pin;
        _server.DisconnectAll();
        UpdateQr();
        AppendLog("Đã đổi mã PIN.");
    }

    public static void OpenUploadFolder()
    {
        Directory.CreateDirectory(Config.UploadDir);
        Process.Start(new ProcessStartInfo(Config.UploadDir) { UseShellExecute = true });
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        // Đóng cửa sổ = ẩn xuống khay hệ thống, app vẫn chạy
        if (!AllowClose && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); return; }
        base.OnFormClosing(e);
    }
}
