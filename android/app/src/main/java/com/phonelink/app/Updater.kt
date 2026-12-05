package com.phonelink.app

import android.app.Activity
import android.app.AlertDialog
import android.content.Context
import android.content.Intent
import android.net.Uri
import android.os.Handler
import android.os.Looper
import android.widget.Toast
import org.json.JSONObject
import java.lang.ref.WeakReference
import java.net.HttpURLConnection
import java.net.URL
import kotlin.concurrent.thread

/**
 * Kiểm tra bản mới trên GitHub Releases.
 * Tự kiểm tra khi mở app (tối đa 6 tiếng/lần) và hiện hộp thoại ở màn hình đang mở.
 */
object Updater {
    private const val API = "https://api.github.com/repos/TheKise/gachimi/releases/latest"
    private const val AUTO_INTERVAL_MS = 6 * 60 * 60 * 1000L

    data class Release(val version: String, val notes: String, val apkUrl: String?, val page: String)

    private val main = Handler(Looper.getMainLooper())
    private var latest: Release? = null
    private var shown = false
    private var foreground: WeakReference<Activity>? = null

    fun current(ctx: Context): String =
        ctx.packageManager.getPackageInfo(ctx.packageName, 0).versionName ?: "0"

    /** a mới hơn b? So từng số: "1.10.0" > "1.9.2". */
    fun isNewer(a: String, b: String): Boolean {
        fun parts(v: String) = v.trimStart('v', 'V').split('.', '-').map { it.toIntOrNull() ?: 0 }
        val x = parts(a); val y = parts(b)
        for (i in 0 until maxOf(x.size, y.size)) {
            val d = x.getOrElse(i) { 0 } - y.getOrElse(i) { 0 }
            if (d != 0) return d > 0
        }
        return false
    }

    private fun fetch(): Release {
        val c = URL(API).openConnection() as HttpURLConnection
        c.connectTimeout = 6000; c.readTimeout = 8000
        c.setRequestProperty("Accept", "application/vnd.github+json")
        c.setRequestProperty("User-Agent", "Gachimi-Android")
        try {
            if (c.responseCode != 200) throw IllegalStateException("HTTP ${c.responseCode}")
            val j = JSONObject(c.inputStream.bufferedReader().readText())
            val assets = j.optJSONArray("assets")
            var apk: String? = null
            if (assets != null) for (i in 0 until assets.length()) {
                val a = assets.getJSONObject(i)
                if (a.optString("name").endsWith(".apk", true)) { apk = a.optString("browser_download_url"); break }
            }
            return Release(j.optString("tag_name").trimStart('v', 'V'), j.optString("body"), apk, j.optString("html_url"))
        } finally { c.disconnect() }
    }

    // ----- gắn vào vòng đời Activity -----
    fun onResume(a: Activity) { foreground = WeakReference(a); showIfNeeded(a) }
    fun onPause(a: Activity) { if (foreground?.get() === a) foreground = null }

    /** Kiểm tra ngầm khi mở app. */
    fun autoCheck(ctx: Context) {
        val sp = ctx.getSharedPreferences("phonelink", Context.MODE_PRIVATE)
        val now = System.currentTimeMillis()
        if (now - sp.getLong("upd_last", 0) < AUTO_INTERVAL_MS) return
        val app = ctx.applicationContext
        thread {
            val r = try { fetch() } catch (_: Exception) { return@thread }
            sp.edit().putLong("upd_last", now).apply()
            main.post {
                latest = r
                if (!isNewer(r.version, current(app))) return@post
                if (sp.getString("upd_skip", null) == r.version) return@post
                foreground?.get()?.let { showIfNeeded(it) }
            }
        }
    }

    /** Nút "Kiểm tra cập nhật". */
    fun manualCheck(a: Activity) {
        Toast.makeText(a, "Đang kiểm tra cập nhật…", Toast.LENGTH_SHORT).show()
        thread {
            val r = try { fetch() } catch (_: Exception) { null }
            a.runOnUiThread {
                if (a.isFinishing || a.isDestroyed) return@runOnUiThread
                when {
                    r == null -> Toast.makeText(a, "Không kiểm tra được. Điện thoại cần có Internet.", Toast.LENGTH_LONG).show()
                    isNewer(r.version, current(a)) -> { latest = r; shown = true; dialog(a, r) }
                    else -> Toast.makeText(a, "Bạn đang dùng bản mới nhất (v${current(a)}) 🐱", Toast.LENGTH_LONG).show()
                }
            }
        }
    }

    private fun showIfNeeded(a: Activity) {
        val r = latest ?: return
        if (shown || a.isFinishing || !isNewer(r.version, current(a))) return
        val sp = a.getSharedPreferences("phonelink", Context.MODE_PRIVATE)
        if (sp.getString("upd_skip", null) == r.version) return
        shown = true
        dialog(a, r)
    }

    private fun dialog(a: Activity, r: Release) {
        val notes = r.notes.replace(Regex("[*`#]"), "").trim().take(600)
        AlertDialog.Builder(a)
            .setTitle("🐱 Có bản Gachimi mới: v${r.version}")
            .setMessage("Bạn đang dùng v${current(a)}.\n\n$notes\n\nBấm \"Tải về\", tải xong mở file để cài đè lên bản cũ (không mất dữ liệu).")
            .setPositiveButton("Tải về") { _, _ ->
                try { a.startActivity(Intent(Intent.ACTION_VIEW, Uri.parse(r.apkUrl ?: r.page))) }
                catch (_: Exception) { Toast.makeText(a, "Không mở được trình duyệt", Toast.LENGTH_LONG).show() }
            }
            .setNeutralButton("Bỏ qua bản này") { _, _ ->
                a.getSharedPreferences("phonelink", Context.MODE_PRIVATE).edit().putString("upd_skip", r.version).apply()
            }
            .setNegativeButton("Để sau", null)
            .show()
    }
}
