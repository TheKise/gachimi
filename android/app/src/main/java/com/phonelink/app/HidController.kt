package com.phonelink.app

import android.annotation.SuppressLint
import android.bluetooth.BluetoothAdapter
import android.bluetooth.BluetoothDevice
import android.bluetooth.BluetoothHidDevice
import android.bluetooth.BluetoothHidDeviceAppSdpSettings
import android.bluetooth.BluetoothManager
import android.bluetooth.BluetoothProfile
import android.content.Context
import java.text.Normalizer
import java.util.concurrent.Executors

/**
 * Biến điện thoại thành thiết bị Bluetooth HID: bàn phím (report 1), chuột (report 2),
 * phím media (report 3). Máy tính thấy nó như chuột + bàn phím Bluetooth thường.
 */
@SuppressLint("MissingPermission")
class HidController(private val ctx: Context, private val onState: (State, String?) -> Unit) {
    enum class State { UNSUPPORTED, STARTING, READY, CONNECTED }

    val adapter: BluetoothAdapter? = ctx.getSystemService(BluetoothManager::class.java)?.adapter
    private var hid: BluetoothHidDevice? = null
    @Volatile var host: BluetoothDevice? = null
        private set
    private val io = Executors.newSingleThreadExecutor()
    private var buttons = 0

    private val callback = object : BluetoothHidDevice.Callback() {
        override fun onAppStatusChanged(pluggedDevice: BluetoothDevice?, registered: Boolean) {
            if (!registered) { host = null; onState(State.STARTING, null); return }
            onState(State.READY, null)
            // Tự kết nối lại máy tính lần trước
            val target = pluggedDevice ?: Prefs.btHost(ctx)?.let { addr -> adapter?.bondedDevices?.firstOrNull { it.address == addr } }
            if (target != null) hid?.connect(target)
        }

        override fun onConnectionStateChanged(device: BluetoothDevice, state: Int) {
            when (state) {
                BluetoothProfile.STATE_CONNECTED -> {
                    host = device
                    Prefs.setBtHost(ctx, device.address)
                    onState(State.CONNECTED, device.name ?: device.address)
                }
                BluetoothProfile.STATE_DISCONNECTED -> if (host == null || host == device) {
                    host = null
                    onState(State.READY, null)
                }
            }
        }

        override fun onGetReport(device: BluetoothDevice, type: Byte, id: Byte, bufferSize: Int) {
            val size = when (id.toInt()) { 1 -> 8; 2 -> 5; 3 -> 2; else -> 0 }
            if (size > 0) hid?.replyReport(device, type, id, ByteArray(size))
            else hid?.reportError(device, BluetoothHidDevice.ERROR_RSP_INVALID_RPT_ID)
        }
    }

    fun start() {
        val a = adapter ?: run { onState(State.UNSUPPORTED, "Điện thoại không có Bluetooth"); return }
        onState(State.STARTING, null)
        val ok = a.getProfileProxy(ctx, object : BluetoothProfile.ServiceListener {
            override fun onServiceConnected(profile: Int, proxy: BluetoothProfile) {
                hid = proxy as BluetoothHidDevice
                val sdp = BluetoothHidDeviceAppSdpSettings(
                    "PhoneLink", "Chuột và bàn phím", "PhoneLink",
                    BluetoothHidDevice.SUBCLASS1_COMBO, DESCRIPTOR,
                )
                val registered = try { hid?.registerApp(sdp, null, null, ctx.mainExecutor, callback) == true } catch (_: Exception) { false }
                if (!registered) onState(State.UNSUPPORTED, "Điện thoại không cho phép chế độ chuột/bàn phím Bluetooth")
            }

            override fun onServiceDisconnected(profile: Int) { hid = null; host = null; onState(State.STARTING, null) }
        }, BluetoothProfile.HID_DEVICE)
        if (!ok) onState(State.UNSUPPORTED, "Điện thoại không hỗ trợ chế độ HID Bluetooth")
    }

    fun stop() {
        try {
            hid?.let { h ->
                host?.let { h.disconnect(it) }
                h.unregisterApp()
                adapter?.closeProfileProxy(BluetoothProfile.HID_DEVICE, h)
            }
        } catch (_: Exception) { }
        hid = null
        host = null
        io.shutdown()
    }

    fun connect(device: BluetoothDevice) { hid?.connect(device) }

    private fun send(id: Int, data: ByteArray) {
        val h = host ?: return
        io.execute { try { hid?.sendReport(h, id, data) } catch (_: Exception) { } }
    }

    // ---------------- Chuột ----------------
    private fun clamp(v: Int) = v.coerceIn(-127, 127)

    fun mouse(dx: Int, dy: Int, wheel: Int = 0, pan: Int = 0) {
        var x = dx; var y = dy; var w = wheel; var p = pan
        do {
            val cx = clamp(x); val cy = clamp(y); val cw = clamp(w); val cp = clamp(p)
            send(2, byteArrayOf(buttons.toByte(), cx.toByte(), cy.toByte(), cw.toByte(), cp.toByte()))
            x -= cx; y -= cy; w -= cw; p -= cp
        } while (x != 0 || y != 0 || w != 0 || p != 0)
    }

    /** bit: 1 = trái, 2 = phải, 4 = giữa */
    fun press(bit: Int, down: Boolean) {
        buttons = if (down) buttons or bit else buttons and bit.inv()
        mouse(0, 0)
    }

    fun click(bit: Int) { press(bit, true); press(bit, false) }

    // ---------------- Bàn phím ----------------
    fun key(code: Int, mods: Int = 0) {
        send(1, byteArrayOf(mods.toByte(), 0, code.toByte(), 0, 0, 0, 0, 0))
        io.execute { Thread.sleep(8) }
        send(1, ByteArray(8))
        io.execute { Thread.sleep(8) }
    }

    /** Chỉ gõ được chữ không dấu (bàn phím HID gửi mã phím, không gửi ký tự). */
    fun typeText(s: String) {
        val plain = Normalizer.normalize(s, Normalizer.Form.NFD)
            .replace(Regex("\\p{Mn}+"), "").replace('đ', 'd').replace('Đ', 'D')
        for (ch in plain) {
            val (code, mods) = usage(ch) ?: continue
            key(code, mods)
        }
    }

    fun media(usage: Int) {
        send(3, byteArrayOf((usage and 0xFF).toByte(), (usage shr 8).toByte()))
        io.execute { Thread.sleep(8) }
        send(3, byteArrayOf(0, 0))
    }

    companion object {
        const val SHIFT = 0x02; const val CTRL = 0x01; const val ALT = 0x04; const val GUI = 0x08

        const val K_ENTER = 0x28; const val K_ESC = 0x29; const val K_BACKSPACE = 0x2A; const val K_TAB = 0x2B
        const val K_SPACE = 0x2C; const val K_DELETE = 0x4C; const val K_F5 = 0x3E
        const val K_RIGHT = 0x4F; const val K_LEFT = 0x50; const val K_DOWN = 0x51; const val K_UP = 0x52
        const val K_PGUP = 0x4B; const val K_PGDN = 0x4E

        const val M_PLAY = 0xCD; const val M_NEXT = 0xB5; const val M_PREV = 0xB6
        const val M_VOL_UP = 0xE9; const val M_VOL_DOWN = 0xEA; const val M_MUTE = 0xE2

        private const val SYMBOLS = "-=[]\\;'`,./"
        private val SYMBOL_CODES = intArrayOf(0x2D, 0x2E, 0x2F, 0x30, 0x31, 0x33, 0x34, 0x35, 0x36, 0x37, 0x38)
        private const val SHIFTED = "_+{}|:\"~<>?"
        private const val SHIFTED_DIGITS = ")!@#$%^&*("

        /** Ký tự → (mã phím HID, phím bổ trợ) theo bố cục bàn phím US. */
        fun usage(c: Char): Pair<Int, Int>? = when (c) {
            in 'a'..'z' -> (0x04 + (c - 'a')) to 0
            in 'A'..'Z' -> (0x04 + (c - 'A')) to SHIFT
            '0' -> 0x27 to 0
            in '1'..'9' -> (0x1E + (c - '1')) to 0
            '\n' -> K_ENTER to 0
            '\t' -> K_TAB to 0
            ' ' -> K_SPACE to 0
            else -> {
                val i = SYMBOLS.indexOf(c)
                val j = SHIFTED.indexOf(c)
                val d = SHIFTED_DIGITS.indexOf(c)
                when {
                    i >= 0 -> SYMBOL_CODES[i] to 0
                    j >= 0 -> SYMBOL_CODES[j] to SHIFT
                    d == 0 -> 0x27 to SHIFT
                    d > 0 -> (0x1E + d - 1) to SHIFT
                    else -> null
                }
            }
        }

        private fun bytes(vararg v: Int) = ByteArray(v.size) { v[it].toByte() }

        val DESCRIPTOR: ByteArray = bytes(
            // Bàn phím — report 1
            0x05, 0x01, 0x09, 0x06, 0xA1, 0x01, 0x85, 0x01,
            0x05, 0x07, 0x19, 0xE0, 0x29, 0xE7, 0x15, 0x00, 0x25, 0x01, 0x75, 0x01, 0x95, 0x08, 0x81, 0x02,
            0x95, 0x01, 0x75, 0x08, 0x81, 0x01,
            0x95, 0x06, 0x75, 0x08, 0x15, 0x00, 0x25, 0x65, 0x05, 0x07, 0x19, 0x00, 0x29, 0x65, 0x81, 0x00,
            0xC0,
            // Chuột — report 2: nút(3 bit), X, Y, cuộn dọc, cuộn ngang
            0x05, 0x01, 0x09, 0x02, 0xA1, 0x01, 0x85, 0x02, 0x09, 0x01, 0xA1, 0x00,
            0x05, 0x09, 0x19, 0x01, 0x29, 0x03, 0x15, 0x00, 0x25, 0x01, 0x95, 0x03, 0x75, 0x01, 0x81, 0x02,
            0x95, 0x01, 0x75, 0x05, 0x81, 0x03,
            0x05, 0x01, 0x09, 0x30, 0x09, 0x31, 0x09, 0x38, 0x15, 0x81, 0x25, 0x7F, 0x75, 0x08, 0x95, 0x03, 0x81, 0x06,
            0x05, 0x0C, 0x0A, 0x38, 0x02, 0x15, 0x81, 0x25, 0x7F, 0x75, 0x08, 0x95, 0x01, 0x81, 0x06,
            0xC0, 0xC0,
            // Phím media — report 3
            0x05, 0x0C, 0x09, 0x01, 0xA1, 0x01, 0x85, 0x03,
            0x15, 0x00, 0x26, 0xFF, 0x03, 0x19, 0x00, 0x2A, 0xFF, 0x03, 0x75, 0x10, 0x95, 0x01, 0x81, 0x00,
            0xC0,
        )
    }
}
