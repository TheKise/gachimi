package com.phonelink.app

import android.Manifest
import android.annotation.SuppressLint
import android.app.Activity
import android.bluetooth.BluetoothAdapter
import android.bluetooth.BluetoothClass
import android.content.Intent
import android.content.pm.PackageManager
import android.os.Build
import android.os.Bundle
import android.view.MotionEvent
import android.view.View
import android.view.WindowManager
import android.widget.Button
import android.widget.EditText
import android.widget.LinearLayout
import android.widget.ScrollView
import android.widget.TextView
import android.widget.Toast
import kotlin.math.hypot
import kotlin.math.min

/** Chế độ Bluetooth: điện thoại là chuột + bàn phím Bluetooth, máy tính không cần cài gì. */
@SuppressLint("MissingPermission", "ClickableViewAccessibility")
class BluetoothActivity : Activity() {
    private var hid: HidController? = null
    private lateinit var status: TextView
    private lateinit var devices: LinearLayout
    private lateinit var controls: LinearLayout
    private var accX = 0f
    private var accY = 0f
    private var accScroll = 0f
    private var accPan = 0f

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)

        val root = vbox().apply { setPadding(dp(12), dp(14), dp(12), dp(24)) }
        root.addView(label("🔵 Chế độ Bluetooth", 22f, bold = true))
        status = label("Đang khởi động…", 14f, C.muted)
        root.addView(status, lp(top = 4))

        // ----- Ghép đôi -----
        val pair = card("Kết nối máy tính")
        pair.addView(label(
            "Lần đầu:\n1. Bấm nút bên dưới để máy tính tìm thấy điện thoại.\n" +
                "2. Trên máy tính: Cài đặt → Bluetooth → Thêm thiết bị → Bluetooth → chọn tên điện thoại.\n" +
                "Lần sau chỉ cần mở màn hình này, điện thoại sẽ tự kết nối lại.", 13f, C.muted))
        pair.addView(button("📡 Cho máy tính tìm thấy điện thoại (2 phút)", primary = true) { makeDiscoverable() }, lp(top = 10))
        devices = vbox()
        pair.addView(devices, lp(top = 4))
        root.addView(pair, lp(top = 12))

        // ----- Điều khiển -----
        controls = vbox()
        val pad = TouchpadView(this)
        pad.listener = object : TouchpadView.Listener {
            override fun onMove(dx: Float, dy: Float) {
                val d = resources.displayMetrics.density
                val v = hypot(dx, dy) / d
                val f = 1.3f * (1f + min(v, 25f) / 10f) / d
                accX += dx * f; accY += dy * f
                val ix = accX.toInt(); val iy = accY.toInt()
                if (ix != 0 || iy != 0) { hid?.mouse(ix, iy); accX -= ix; accY -= iy }
            }

            override fun onScroll(dx: Float, dy: Float) {
                val step = dp(18).toFloat()
                accScroll += dy; accPan -= dx
                val w = (accScroll / step).toInt(); val p = (accPan / step).toInt()
                if (w != 0 || p != 0) { hid?.mouse(0, 0, w, p); accScroll -= w * step; accPan -= p * step }
            }

            override fun onClick(bit: Int) { hid?.click(bit) }
            override fun onPress(bit: Int, down: Boolean) { hid?.press(bit, down) }
        }
        controls.addView(pad, lp(h = dp(300)))

        val mouseRow = hbox()
        mouseRow.addView(holdButton("Trái", 1), lp(w = 0, weight = 1f, right = 4))
        mouseRow.addView(holdButton("Giữa", 4), lp(w = 0, weight = 0.6f, left = 4, right = 4))
        mouseRow.addView(holdButton("Phải", 2), lp(w = 0, weight = 1f, left = 4))
        controls.addView(mouseRow, lp(top = 8))

        val kb = card("Bàn phím")
        val input = EditText(this).apply {
            hint = "Nhập chữ (chỉ gõ được chữ không dấu)"
            setTextColor(C.text); setHintTextColor(C.muted)
            background = rounded(C.bg, 10)
            setPadding(dp(10), dp(10), dp(10), dp(10))
        }
        kb.addView(input)
        val sendRow = hbox()
        sendRow.addView(button("Gửi chữ", primary = true) { hid?.typeText(input.text.toString()); input.setText("") }, lp(w = 0, weight = 1f, right = 4))
        sendRow.addView(button("Gửi + Enter") { hid?.typeText(input.text.toString() + "\n"); input.setText("") }, lp(w = 0, weight = 1f, left = 4))
        kb.addView(sendRow, lp(top = 8))
        kb.addView(grid(4, listOf(
            "Esc" to { hid?.key(HidController.K_ESC) },
            "Tab" to { hid?.key(HidController.K_TAB) },
            "⌫" to { hid?.key(HidController.K_BACKSPACE) },
            "Enter" to { hid?.key(HidController.K_ENTER) },
            "←" to { hid?.key(HidController.K_LEFT) },
            "↑" to { hid?.key(HidController.K_UP) },
            "↓" to { hid?.key(HidController.K_DOWN) },
            "→" to { hid?.key(HidController.K_RIGHT) },
            "Ctrl+C" to { hid?.key(0x06, HidController.CTRL) },
            "Ctrl+V" to { hid?.key(0x19, HidController.CTRL) },
            "Ctrl+Z" to { hid?.key(0x1D, HidController.CTRL) },
            "Alt+Tab" to { hid?.key(HidController.K_TAB, HidController.ALT) },
            "Win+D" to { hid?.key(0x07, HidController.GUI) },
            "Space" to { hid?.key(HidController.K_SPACE) },
            "Del" to { hid?.key(HidController.K_DELETE) },
            "F5" to { hid?.key(HidController.K_F5) },
        )), lp(top = 8))
        controls.addView(kb, lp(top = 12))

        val media = card("Media & trình chiếu")
        media.addView(grid(3, listOf(
            "⏮" to { hid?.media(HidController.M_PREV) },
            "⏯" to { hid?.media(HidController.M_PLAY) },
            "⏭" to { hid?.media(HidController.M_NEXT) },
            "🔉" to { hid?.media(HidController.M_VOL_DOWN) },
            "🔇" to { hid?.media(HidController.M_MUTE) },
            "🔊" to { hid?.media(HidController.M_VOL_UP) },
            "◀ Slide trước" to { hid?.key(HidController.K_PGUP) },
            "▶ F5" to { hid?.key(HidController.K_F5) },
            "Slide sau ▶" to { hid?.key(HidController.K_PGDN) },
        )), lp())
        controls.addView(media, lp(top = 12))
        root.addView(controls, lp(top = 12))

        setContentView(ScrollView(this).apply { addView(root) })
        ensurePermissions()
    }

    override fun onResume() {
        super.onResume()
        Updater.onResume(this)
    }

    override fun onPause() {
        Updater.onPause(this)
        super.onPause()
    }

    private fun holdButton(text: String, bit: Int): Button = button(text) { }.apply {
        setOnTouchListener { v, e ->
            when (e.actionMasked) {
                MotionEvent.ACTION_DOWN -> { v.isPressed = true; hid?.press(bit, true) }
                MotionEvent.ACTION_UP, MotionEvent.ACTION_CANCEL -> { v.isPressed = false; hid?.press(bit, false) }
            }
            true
        }
    }

    private fun grid(cols: Int, items: List<Pair<String, () -> Unit>>): LinearLayout {
        val g = vbox()
        items.chunked(cols).forEach { row ->
            val r = hbox()
            row.forEach { (t, f) -> r.addView(button(t) { f() }.apply { textSize = 13f; minHeight = dp(44) }, lp(w = 0, weight = 1f, left = 3, right = 3)) }
            repeat(cols - row.size) { r.addView(View(this), lp(w = 0, weight = 1f)) }
            g.addView(r, lp(top = 6))
        }
        return g
    }

    // ---------------- Quyền & khởi động ----------------
    private val needed get() = if (Build.VERSION.SDK_INT >= 31)
        arrayOf(Manifest.permission.BLUETOOTH_CONNECT, Manifest.permission.BLUETOOTH_ADVERTISE) else emptyArray()

    private fun ensurePermissions() {
        val missing = needed.filter { checkSelfPermission(it) != PackageManager.PERMISSION_GRANTED }
        if (missing.isEmpty()) startBluetooth() else requestPermissions(missing.toTypedArray(), REQ_PERM)
    }

    override fun onRequestPermissionsResult(requestCode: Int, permissions: Array<out String>, grantResults: IntArray) {
        if (requestCode != REQ_PERM) return
        if (grantResults.all { it == PackageManager.PERMISSION_GRANTED }) startBluetooth()
        else status.text = "Cần quyền \"Thiết bị ở gần\" (Bluetooth) để dùng chế độ này. Hãy cấp quyền trong Cài đặt → Ứng dụng → Gachimi."
    }

    private fun startBluetooth() {
        val adapter = getSystemService(android.bluetooth.BluetoothManager::class.java)?.adapter
        if (adapter == null) { status.text = "Điện thoại không có Bluetooth."; return }
        if (!adapter.isEnabled) {
            @Suppress("DEPRECATION")
            startActivityForResult(Intent(BluetoothAdapter.ACTION_REQUEST_ENABLE), REQ_ENABLE)
            return
        }
        hid?.stop()
        hid = HidController(this) { state, info -> runOnUiThread { onState(state, info) } }.also { it.start() }
    }

    @Deprecated("Deprecated in Java")
    override fun onActivityResult(requestCode: Int, resultCode: Int, data: Intent?) {
        if (requestCode == REQ_ENABLE) {
            if (resultCode == RESULT_OK) startBluetooth() else status.text = "Hãy bật Bluetooth để dùng chế độ này."
        }
    }

    private fun onState(state: HidController.State, info: String?) {
        when (state) {
            HidController.State.UNSUPPORTED -> { status.text = "⚠ ${info ?: "Không hỗ trợ"}"; status.setTextColor(C.danger) }
            HidController.State.STARTING -> { status.text = "Đang khởi động Bluetooth…"; status.setTextColor(C.muted) }
            HidController.State.READY -> { status.text = "Sẵn sàng — chưa kết nối máy tính nào."; status.setTextColor(C.muted) }
            HidController.State.CONNECTED -> { status.text = "✓ Đã kết nối: $info"; status.setTextColor(C.ok) }
        }
        refreshDevices()
    }

    private fun refreshDevices() {
        devices.removeAllViews()
        val h = hid ?: return
        val bonded = try { h.adapter?.bondedDevices?.toList() ?: emptyList() } catch (_: Exception) { emptyList() }
        val computers = bonded.filter { it.bluetoothClass?.majorDeviceClass == BluetoothClass.Device.Major.COMPUTER }
        if (computers.isEmpty()) return
        devices.addView(label("Máy tính đã ghép đôi:", 13f, C.muted), lp(top = 10))
        for (d in computers) {
            val connected = h.host?.address == d.address
            devices.addView(button((if (connected) "✓ " else "💻 ") + (d.name ?: d.address)) {
                if (!connected) { h.connect(d); Toast.makeText(this, "Đang kết nối…", Toast.LENGTH_SHORT).show() }
            }, lp(top = 6))
        }
    }

    private fun makeDiscoverable() {
        try {
            startActivity(Intent(BluetoothAdapter.ACTION_REQUEST_DISCOVERABLE).putExtra(BluetoothAdapter.EXTRA_DISCOVERABLE_DURATION, 120))
        } catch (e: Exception) {
            Toast.makeText(this, "Không bật được chế độ tìm thấy: ${e.message}", Toast.LENGTH_LONG).show()
        }
    }

    override fun onDestroy() {
        hid?.stop()
        hid = null
        super.onDestroy()
    }

    companion object {
        const val REQ_PERM = 11
        const val REQ_ENABLE = 12
    }
}
