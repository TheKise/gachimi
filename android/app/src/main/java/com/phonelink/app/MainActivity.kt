package com.phonelink.app

import android.app.Activity
import android.app.AlertDialog
import android.content.Intent
import android.net.Uri
import android.os.Bundle
import android.text.InputFilter
import android.text.InputType
import android.view.Gravity
import android.widget.EditText
import android.widget.LinearLayout
import android.widget.ScrollView
import android.widget.Switch
import android.widget.TextView
import android.widget.Toast
import com.google.zxing.integration.android.IntentIntegrator

/** Màn hình chính: tìm & kết nối máy tính (Wi-Fi), quét QR, hoặc vào chế độ Bluetooth. */
class MainActivity : Activity() {
    private lateinit var savedCard: LinearLayout
    private lateinit var foundList: LinearLayout
    private lateinit var foundStatus: TextView
    private var autoTried = false
    @Volatile private var searching = false

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        autoTried = savedInstanceState != null

        val root = vbox().apply { setPadding(dp(16), dp(20), dp(16), dp(28)) }
        root.addView(label("🐱 Gachimi", 26f, bold = true))
        root.addView(label("Điều khiển máy tính từ điện thoại", 14f, C.muted), lp(top = 2))

        savedCard = card("Máy tính đã lưu")
        root.addView(savedCard, lp(top = 16))

        val found = card("Máy tính trong mạng Wi-Fi")
        foundStatus = label("", 13f, C.muted)
        foundList = vbox()
        found.addView(foundStatus)
        found.addView(foundList, lp(top = 6))
        found.addView(button("🔄 Tìm lại") { discover() }, lp(top = 8))
        root.addView(found, lp(top = 12))

        val other = card("Cách kết nối khác")
        other.addView(button("📷 Quét mã QR trên máy tính", primary = true) { scanQr() })
        other.addView(button("⌨️ Nhập địa chỉ thủ công") { manualDialog() }, lp(top = 8))
        root.addView(other, lp(top = 12))

        val bt = card("Không có Wi-Fi?")
        bt.addView(label("Chế độ Bluetooth biến điện thoại thành chuột + bàn phím Bluetooth. Máy tính không cần cài gì, nhưng chỉ có chuột, phím và media.", 13f, C.muted))
        bt.addView(button("🔵 Chế độ Bluetooth") { startActivity(Intent(this, BluetoothActivity::class.java)) }, lp(top = 8))
        root.addView(bt, lp(top = 12))

        val settings = card("Cài đặt")
        settings.addView(Switch(this).apply {
            text = "Phím âm lượng chuyển slide (khi đang điều khiển qua Wi-Fi)"
            setTextColor(C.text)
            textSize = 14f
            isChecked = Prefs.volumeKeys(this@MainActivity)
            setOnCheckedChangeListener { _, v -> Prefs.setVolumeKeys(this@MainActivity, v) }
        })
        settings.addView(label("Mẹo: đang xem ảnh/video, bấm Chia sẻ → Gachimi để gửi sang máy tính.", 13f, C.muted), lp(top = 10))
        settings.addView(button("🔄 Kiểm tra cập nhật (đang dùng v${Updater.current(this)})") { Updater.manualCheck(this) }, lp(top = 10))
        root.addView(settings, lp(top = 12))

        setContentView(ScrollView(this).apply { isFillViewport = true; addView(root) })
        Updater.autoCheck(this)
    }

    override fun onPause() {
        Updater.onPause(this)
        super.onPause()
    }

    override fun onResume() {
        super.onResume()
        Updater.onResume(this)
        refreshSaved()
        discover()
        // Mở app → tự vào màn điều khiển nếu máy tính đã lưu đang bật
        if (!autoTried) {
            autoTried = true
            Prefs.load(this)?.let { reconnect(it, quiet = true) }
        }
    }

    override fun onSaveInstanceState(outState: Bundle) {
        super.onSaveInstanceState(outState)
        outState.putBoolean("auto", true)
    }

    private fun refreshSaved() {
        while (savedCard.childCount > 1) savedCard.removeViewAt(1)
        val pc = Prefs.load(this)
        if (pc == null) { savedCard.visibility = android.view.View.GONE; return }
        savedCard.visibility = android.view.View.VISIBLE
        savedCard.addView(button("💻 ${pc.name}  ·  ${pc.host}", primary = true) {
            reconnect(pc, quiet = false)
        })
        savedCard.addView(button("Quên máy này") { Prefs.forget(this); refreshSaved() }, lp(top = 8))
    }

    private fun discover() {
        if (searching) return
        searching = true
        foundStatus.text = "Đang tìm…"
        Thread {
            val list = Discovery.discover()
            runOnUiThread {
                searching = false
                foundList.removeAllViews()
                foundStatus.text = if (list.isEmpty())
                    "Không thấy máy tính nào. Kiểm tra: app Gachimi đang chạy trên máy tính, và điện thoại bắt cùng Wi-Fi."
                else "Chạm để kết nối:"
                for (f in list) {
                    foundList.addView(button("💻 ${f.name}  ·  ${f.host}") { pick(f) }, lp(top = 6))
                }
            }
        }.start()
    }

    /** Máy tính đã lưu: tự kết nối (tìm lại nếu IP đổi), chỉ hỏi PIN khi máy tính đã quên điện thoại này. */
    private fun reconnect(pc: Pc, quiet: Boolean) {
        foundStatus.text = "Đang kết nối lại ${pc.name}…"
        Thread {
            val r = Api.resolve(this, pc)
            runOnUiThread {
                if (isFinishing) return@runOnUiThread
                when (r) {
                    is Api.Resolve.Ok -> { refreshSaved(); openControl() }
                    Api.Resolve.NeedPin -> askPin(pc.host, pc.port, pc.name, "Máy tính đã quên điện thoại này — nhập PIN một lần nữa")
                    Api.Resolve.NotFound -> {
                        foundStatus.text = "Không thấy ${pc.name}. Máy tính đã bật Gachimi và cùng Wi-Fi chưa?"
                        if (!quiet) Toast.makeText(this, "Không tìm thấy ${pc.name} trong Wi-Fi", Toast.LENGTH_LONG).show()
                    }
                }
            }
        }.start()
    }

    private fun pick(f: Found) {
        val pin = Prefs.pinFor(this, f.host, f.id)
        if (pin != null) connect(f.host, f.port, pin, f.name) else askPin(f.host, f.port, f.name, null)
    }

    private fun connect(host: String, port: Int, pin: String, nameHint: String?) {
        Toast.makeText(this, "Đang kết nối…", Toast.LENGTH_SHORT).show()
        Thread {
            val r = Api.check(host, port, pin)
            // Lần đầu nhập PIN đúng → xin mã thiết bị quen để lần sau tự kết nối
            val secret = if (r.status == Api.Status.OK && pin.length == 6 && pin.all { it.isDigit() })
                Api.pair(this, host, port, pin) ?: pin else pin
            runOnUiThread {
                when (r.status) {
                    Api.Status.OK -> {
                        Prefs.save(this, Pc(host, port, secret, r.name ?: nameHint ?: host, r.id))
                        refreshSaved()
                        openControl()
                    }
                    Api.Status.BAD_PIN -> askPin(host, port, nameHint, "Sai mã PIN (hoặc máy tính đã đổi PIN)")
                    Api.Status.UNREACHABLE -> AlertDialog.Builder(this)
                        .setTitle("Không kết nối được")
                        .setMessage("Không tới được $host:$port.\n\n• App Gachimi trên máy tính đã bật chưa?\n• Điện thoại có cùng Wi-Fi với máy tính không (tắt 4G/VPN)?\n• Tường lửa Windows đã cho phép Gachimi chưa?")
                        .setPositiveButton("OK", null).show()
                }
            }
        }.start()
    }

    private fun openControl() {
        startActivity(Intent(this, ControlActivity::class.java))
    }

    private fun askPin(host: String, port: Int, name: String?, error: String?) {
        val input = EditText(this).apply {
            inputType = InputType.TYPE_CLASS_NUMBER
            filters = arrayOf(InputFilter.LengthFilter(6))
            gravity = Gravity.CENTER
            textSize = 24f
            hint = "000000"
        }
        val box = vbox().apply {
            setPadding(dp(20), dp(8), dp(20), 0)
            if (error != null) addView(label(error, 13f, C.danger))
            addView(label("Mã PIN hiện trong cửa sổ Gachimi trên máy tính.", 13f, C.muted))
            addView(input)
        }
        AlertDialog.Builder(this)
            .setTitle("Nhập mã PIN cho ${name ?: host}")
            .setView(box)
            .setPositiveButton("Kết nối") { _, _ -> connect(host, port, input.text.toString().trim(), name) }
            .setNegativeButton("Huỷ", null)
            .show()
        input.requestFocus()
    }

    private fun manualDialog() {
        val ip = EditText(this).apply {
            hint = "Địa chỉ, ví dụ 192.168.1.10"
            inputType = InputType.TYPE_CLASS_TEXT or InputType.TYPE_TEXT_VARIATION_URI
            Prefs.load(this@MainActivity)?.let { setText(it.host) }
        }
        val pin = EditText(this).apply {
            hint = "Mã PIN (6 số)"
            inputType = InputType.TYPE_CLASS_NUMBER
            filters = arrayOf(InputFilter.LengthFilter(6))
        }
        val box = vbox().apply { setPadding(dp(20), dp(8), dp(20), 0); addView(ip); addView(pin) }
        AlertDialog.Builder(this)
            .setTitle("Nhập thủ công")
            .setView(box)
            .setPositiveButton("Kết nối") { _, _ ->
                val raw = ip.text.toString().trim().removePrefix("http://").trimEnd('/')
                val host = raw.substringBefore(':')
                val port = raw.substringAfter(':', "8765").toIntOrNull() ?: 8765
                if (host.isNotEmpty()) connect(host, port, pin.text.toString().trim(), null)
            }
            .setNegativeButton("Huỷ", null)
            .show()
    }

    private fun scanQr() {
        IntentIntegrator(this)
            .setDesiredBarcodeFormats(IntentIntegrator.QR_CODE)
            .setOrientationLocked(false)
            .setBeepEnabled(false)
            .setPrompt("Quét mã QR trong cửa sổ Gachimi trên máy tính")
            .initiateScan()
    }

    @Deprecated("Deprecated in Java")
    override fun onActivityResult(requestCode: Int, resultCode: Int, data: Intent?) {
        val result = IntentIntegrator.parseActivityResult(requestCode, resultCode, data)
        if (result == null) { super.onActivityResult(requestCode, resultCode, data); return }
        val text = result.contents ?: return
        val uri = Uri.parse(text)
        val pin = uri.getQueryParameter("pin")
        val host = uri.host
        if (uri.scheme != "http" || host == null || pin == null) {
            Toast.makeText(this, "Mã QR này không phải của Gachimi", Toast.LENGTH_LONG).show()
            return
        }
        connect(host, if (uri.port > 0) uri.port else 8765, pin, null)
    }
}
