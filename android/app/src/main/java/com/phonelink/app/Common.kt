package com.phonelink.app

import android.content.Context
import android.graphics.Typeface
import android.graphics.drawable.GradientDrawable
import android.graphics.drawable.StateListDrawable
import android.net.Uri
import android.os.Build
import android.provider.OpenableColumns
import android.provider.Settings
import android.view.Gravity
import android.view.ViewGroup
import android.widget.Button
import android.widget.LinearLayout
import android.widget.TextView
import org.json.JSONObject
import java.io.IOException
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.HttpURLConnection
import java.net.InetAddress
import java.net.NetworkInterface
import java.net.SocketTimeoutException
import java.net.URL

// ======================= Màu & giao diện =======================
object C {
    const val bg = 0xFF0F1115.toInt()
    const val card = 0xFF181B22.toInt()
    const val card2 = 0xFF21252E.toInt()
    const val line = 0xFF2B303B.toInt()
    const val text = 0xFFE8EAF0.toInt()
    const val muted = 0xFF8A91A0.toInt()
    const val accent = 0xFF4F8CFF.toInt()
    const val danger = 0xFFFF6262.toInt()
    const val ok = 0xFF3CCF7A.toInt()
}

fun Context.dp(v: Number): Int = (v.toFloat() * resources.displayMetrics.density).toInt()

fun Context.rounded(color: Int, radiusDp: Int = 12, stroke: Int? = C.line) = GradientDrawable().apply {
    setColor(color)
    cornerRadius = dp(radiusDp).toFloat()
    if (stroke != null) setStroke(dp(1), stroke)
}

fun Context.button(text: String, primary: Boolean = false, onClick: () -> Unit): Button = Button(this).apply {
    this.text = text
    isAllCaps = false
    textSize = 15f
    setTextColor(C.text)
    stateListAnimator = null
    minHeight = dp(48)
    setPadding(dp(12), dp(10), dp(12), dp(10))
    background = StateListDrawable().apply {
        addState(intArrayOf(android.R.attr.state_pressed), rounded(C.accent, stroke = C.accent))
        addState(intArrayOf(), if (primary) rounded(C.accent, stroke = C.accent) else rounded(C.card2))
    }
    setOnClickListener { onClick() }
}

fun Context.label(text: String, size: Float = 15f, color: Int = C.text, bold: Boolean = false): TextView = TextView(this).apply {
    this.text = text
    textSize = size
    setTextColor(color)
    if (bold) typeface = Typeface.DEFAULT_BOLD
}

fun Context.vbox(): LinearLayout = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL }

fun Context.hbox(): LinearLayout = LinearLayout(this).apply { orientation = LinearLayout.HORIZONTAL; gravity = Gravity.CENTER_VERTICAL }

/** Thẻ có tiêu đề nhỏ phía trên. */
fun Context.card(title: String?): LinearLayout = vbox().apply {
    background = rounded(C.card, 14)
    setPadding(dp(12), dp(12), dp(12), dp(12))
    if (title != null) addView(label(title.uppercase(), 12f, C.muted, bold = true), lp(bottom = 8))
}

fun Context.lp(
    w: Int = ViewGroup.LayoutParams.MATCH_PARENT,
    h: Int = ViewGroup.LayoutParams.WRAP_CONTENT,
    weight: Float = 0f, top: Int = 0, bottom: Int = 0, left: Int = 0, right: Int = 0,
) = LinearLayout.LayoutParams(w, h, weight).apply { setMargins(dp(left), dp(top), dp(right), dp(bottom)) }

// ======================= Lưu cài đặt =======================
/** pin: mã PIN hoặc mã riêng của thiết bị quen. id: mã cố định của máy tính (nhận ra máy kể cả khi IP đổi). */
data class Pc(val host: String, val port: Int, val pin: String, val name: String, val id: String = "") {
    val base get() = "http://$host:$port"
}

object Prefs {
    private fun sp(c: Context) = c.getSharedPreferences("phonelink", Context.MODE_PRIVATE)

    fun load(c: Context): Pc? {
        val s = sp(c)
        val host = s.getString("host", null) ?: return null
        return Pc(host, s.getInt("port", 8765), s.getString("pin", "") ?: "", s.getString("name", host) ?: host, s.getString("pc_id", "") ?: "")
    }

    fun save(c: Context, pc: Pc) = sp(c).edit()
        .putString("host", pc.host).putInt("port", pc.port).putString("pin", pc.pin).putString("name", pc.name)
        .putString("pin_${pc.host}", pc.pin)
        .putString("pc_id", pc.id)
        .apply { if (pc.id.isNotEmpty()) putString("tok_${pc.id}", pc.pin) }
        .apply()

    fun forget(c: Context) = sp(c).edit().remove("host").apply()
    fun pinFor(c: Context, host: String, id: String = ""): String? =
        (if (id.isNotEmpty()) sp(c).getString("tok_$id", null) else null) ?: sp(c).getString("pin_$host", null)

    fun volumeKeys(c: Context) = sp(c).getBoolean("vol", false)
    fun setVolumeKeys(c: Context, v: Boolean) = sp(c).edit().putBoolean("vol", v).apply()

    fun btHost(c: Context): String? = sp(c).getString("bt_host", null)
    fun setBtHost(c: Context, addr: String?) = sp(c).edit().putString("bt_host", addr).apply()

    fun deviceName(c: Context): String =
        Settings.Global.getString(c.contentResolver, Settings.Global.DEVICE_NAME)?.takeIf { it.isNotBlank() }
            ?: "${Build.MANUFACTURER} ${Build.MODEL}"
}

// ======================= Dò tìm máy tính trong mạng =======================
data class Found(val host: String, val port: Int, val name: String, val id: String = "")

object Discovery {
    private const val PORT = 8766
    private val MSG = "PHONELINK_DISCOVER_V1".toByteArray()

    private fun broadcastAddresses(): List<InetAddress> {
        val list = mutableListOf(InetAddress.getByName("255.255.255.255"))
        try {
            NetworkInterface.getNetworkInterfaces()?.toList()?.forEach { ni ->
                if (ni.isUp && !ni.isLoopback) ni.interfaceAddresses.forEach { ia -> ia.broadcast?.let { list.add(it) } }
            }
        } catch (_: Exception) { }
        return list.distinct()
    }

    /** Gửi gói broadcast, chờ các máy tính chạy Gachimi trả lời. Chạy ở luồng nền. */
    fun discover(timeoutMs: Long = 1500): List<Found> {
        val out = LinkedHashMap<String, Found>()
        try {
            DatagramSocket().use { s ->
                s.broadcast = true
                s.soTimeout = 250
                val targets = broadcastAddresses()
                repeat(2) { for (a in targets) try { s.send(DatagramPacket(MSG, MSG.size, a, PORT)) } catch (_: Exception) { } }
                val end = System.currentTimeMillis() + timeoutMs
                val buf = ByteArray(2048)
                while (System.currentTimeMillis() < end) {
                    try {
                        val p = DatagramPacket(buf, buf.size)
                        s.receive(p)
                        val j = JSONObject(String(p.data, 0, p.length, Charsets.UTF_8))
                        if (j.optString("app") == "PhoneLink") {
                            val host = p.address.hostAddress ?: continue
                            out[host] = Found(host, j.optInt("port", 8765), j.optString("name", host), j.optString("id", ""))
                        }
                    } catch (_: SocketTimeoutException) {
                    } catch (_: Exception) { }
                }
            }
        } catch (_: Exception) { }
        return out.values.toList()
    }
}

// ======================= Gọi máy tính qua HTTP =======================
object Api {
    enum class Status { OK, BAD_PIN, UNREACHABLE }

    data class Check(val status: Status, val name: String?, val id: String)

    /** Kiểm tra mã PIN (hoặc mã thiết bị quen). Trả về trạng thái, tên và mã của máy tính. */
    fun check(host: String, port: Int, pin: String): Check = try {
        val c = URL("http://$host:$port/api/check").openConnection() as HttpURLConnection
        c.connectTimeout = 2500
        c.readTimeout = 2500
        c.setRequestProperty("x-pin", pin)
        val code = c.responseCode
        val body = try { (if (code == 200) c.inputStream else c.errorStream)?.bufferedReader()?.readText() ?: "" } catch (_: Exception) { "" }
        c.disconnect()
        val j = try { JSONObject(body) } catch (_: Exception) { JSONObject() }
        val name = j.optString("name").ifBlank { null }
        when (code) {
            200 -> Check(Status.OK, name, j.optString("id", ""))
            401 -> Check(Status.BAD_PIN, null, "")
            else -> Check(Status.UNREACHABLE, null, "")
        }
    } catch (_: Exception) {
        Check(Status.UNREACHABLE, null, "")
    }

    /** Đổi PIN lấy mã riêng của thiết bị quen. null nếu máy tính chưa hỗ trợ / lỗi. */
    fun pair(ctx: Context, host: String, port: Int, pin: String): String? = try {
        val c = URL("http://$host:$port/api/pair?name=" + Uri.encode(Prefs.deviceName(ctx))).openConnection() as HttpURLConnection
        c.connectTimeout = 3000; c.readTimeout = 3000
        c.requestMethod = "POST"
        c.setRequestProperty("x-pin", pin)
        val ok = c.responseCode == 200
        val token = if (ok) JSONObject(c.inputStream.bufferedReader().readText()).optString("token").ifBlank { null } else null
        c.disconnect()
        token
    } catch (_: Exception) { null }

    sealed class Resolve {
        data class Ok(val pc: Pc) : Resolve()
        object NeedPin : Resolve()
        object NotFound : Resolve()
    }

    /**
     * Tìm lại máy tính đã lưu: thử địa chỉ cũ; nếu không tới được (IP đổi, Wi-Fi vừa bật lại…)
     * thì dò trong mạng theo mã máy tính rồi lưu địa chỉ mới. Chạy ở luồng nền.
     */
    fun resolve(ctx: Context, pc: Pc, rounds: Int = 3): Resolve {
        repeat(rounds) { round ->
            val r = check(pc.host, pc.port, pc.pin)
            if (r.status == Status.OK) {
                var fixed = pc.copy(name = r.name ?: pc.name, id = r.id.ifEmpty { pc.id })
                // Bản cũ lưu PIN → đổi sang mã thiết bị quen (không phụ thuộc PIN nữa)
                if (pc.pin.length == 6 && pc.pin.all { it.isDigit() })
                    pair(ctx, pc.host, pc.port, pc.pin)?.let { fixed = fixed.copy(pin = it) }
                if (fixed != pc) Prefs.save(ctx, fixed)
                return Resolve.Ok(fixed)
            }
            if (r.status == Status.BAD_PIN) return Resolve.NeedPin
            val found = Discovery.discover(1200).firstOrNull {
                if (pc.id.isNotEmpty() && it.id.isNotEmpty()) it.id == pc.id else it.name == pc.name
            }
            if (found != null && found.host != pc.host) {
                val moved = pc.copy(host = found.host, port = found.port)
                val r2 = check(moved.host, moved.port, moved.pin)
                if (r2.status == Status.OK) {
                    val fixed = moved.copy(name = r2.name ?: moved.name, id = r2.id.ifEmpty { moved.id })
                    Prefs.save(ctx, fixed)
                    return Resolve.Ok(fixed)
                }
                if (r2.status == Status.BAD_PIN) return Resolve.NeedPin
            }
            if (round < rounds - 1) Thread.sleep(1500)
        }
        return Resolve.NotFound
    }

    /** Gửi một lệnh (open / clip_set / text / chat / keys). */
    fun cmd(ctx: Context, pc: Pc, json: JSONObject): Boolean = try {
        val c = URL("${pc.base}/api/cmd?name=" + Uri.encode(Prefs.deviceName(ctx))).openConnection() as HttpURLConnection
        c.connectTimeout = 3000
        c.readTimeout = 5000
        c.requestMethod = "POST"
        c.doOutput = true
        c.setRequestProperty("x-pin", pc.pin)
        c.setRequestProperty("Content-Type", "application/json")
        c.outputStream.use { it.write(json.toString().toByteArray()) }
        val ok = c.responseCode == 200
        c.disconnect()
        ok
    } catch (_: Exception) {
        false
    }

    fun displayName(ctx: Context, uri: Uri): Pair<String, Long> {
        var name = uri.lastPathSegment?.substringAfterLast('/') ?: "file"
        var size = -1L
        try {
            ctx.contentResolver.query(uri, arrayOf(OpenableColumns.DISPLAY_NAME, OpenableColumns.SIZE), null, null, null)?.use { cur ->
                if (cur.moveToFirst()) {
                    cur.getString(0)?.let { name = it }
                    if (!cur.isNull(1)) size = cur.getLong(1)
                }
            }
        } catch (_: Exception) { }
        return name to size
    }

    /** Gửi một file sang máy tính, báo tiến độ (đã gửi, tổng). */
    fun upload(ctx: Context, pc: Pc, uri: Uri, progress: (Long, Long) -> Unit): String {
        val (name, size) = displayName(ctx, uri)
        val c = URL("${pc.base}/upload?name=" + Uri.encode(name)).openConnection() as HttpURLConnection
        c.connectTimeout = 4000
        c.readTimeout = 60000
        c.requestMethod = "POST"
        c.doOutput = true
        c.setRequestProperty("x-pin", pc.pin)
        c.setRequestProperty("Content-Type", "application/octet-stream")
        if (size > 0) c.setFixedLengthStreamingMode(size) else c.setChunkedStreamingMode(64 * 1024)
        val input = ctx.contentResolver.openInputStream(uri) ?: throw IOException("Không đọc được file")
        input.use { inp ->
            c.outputStream.use { out ->
                val buf = ByteArray(64 * 1024)
                var sent = 0L
                var lastReport = 0L
                while (true) {
                    val n = inp.read(buf)
                    if (n < 0) break
                    out.write(buf, 0, n)
                    sent += n
                    val now = System.currentTimeMillis()
                    if (now - lastReport > 100) { progress(sent, size); lastReport = now }
                }
                progress(sent, size)
            }
        }
        val code = c.responseCode
        c.disconnect()
        if (code == 401) throw IOException("Sai mã PIN — hãy kết nối lại trong app")
        if (code != 200) throw IOException("Máy tính báo lỗi $code")
        return name
    }
}
