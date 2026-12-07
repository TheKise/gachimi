package com.phonelink.app

import android.app.Activity
import android.app.AlertDialog
import android.content.Context
import android.content.Intent
import android.net.Uri
import android.os.Handler
import android.os.Looper
import android.widget.ProgressBar
import android.widget.Toast
import androidx.core.content.FileProvider
import org.json.JSONObject
import java.io.File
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
            if (!isNewer(r.version, current(app)) || sp.getString("upd_skip", null) == r.version) {
                main.post { latest = r }
                return@thread
            }
            // Có bản mới: tải ngầm luôn, xong mới hỏi "Cài ngay" (chỉ cần một chạm)
            try { download(app, r) { } } catch (_: Exception) { }
            main.post {
                latest = r
                foreground?.get()?.let { showIfNeeded(it) }
            }
        }
    }

    // ----- Tải và cài APK trực tiếp -----
    private fun apkFile(ctx: Context, r: Release) = File(File(ctx.cacheDir, "updates"), "Gachimi-${r.version}.apk")

    /** Tải APK về bộ nhớ đệm của app (dùng lại nếu đã tải). Chạy ở luồng nền. */
    private fun download(ctx: Context, r: Release, progress: (Int) -> Unit): File {
        val f = apkFile(ctx, r)
        if (f.exists() && f.length() > 100_000) return f
        val url = r.apkUrl ?: throw IllegalStateException("Bản phát hành không có file APK")
        f.parentFile?.listFiles()?.forEach { it.delete() } // xoá bản tải cũ
        f.parentFile?.mkdirs()
        val tmp = File(f.path + ".part")
        var c = URL(url).openConnection() as HttpURLConnection
        c.connectTimeout = 10000; c.readTimeout = 20000
        c.setRequestProperty("User-Agent", "Gachimi-Android")
        c.instanceFollowRedirects = true
        try {
            if (c.responseCode !in 200..299) throw IllegalStateException("HTTP ${c.responseCode}")
            val total = c.contentLengthLong
            var done = 0L
            c.inputStream.use { input ->
                tmp.outputStream().use { out ->
                    val buf = ByteArray(64 * 1024)
                    while (true) {
                        val n = input.read(buf)
                        if (n < 0) break
                        out.write(buf, 0, n)
                        done += n
                        if (total > 0) progress((done * 100 / total).toInt())
                    }
                }
            }
            if (total > 0 && done != total) throw IllegalStateException("Tải chưa xong")
        } finally { c.disconnect() }
        if (!tmp.renameTo(f)) throw IllegalStateException("Không lưu được file")
        return f
    }

    private fun install(a: Activity, f: File) {
        try {
            val uri = FileProvider.getUriForFile(a, a.packageName + ".files", f)
            a.startActivity(Intent(Intent.ACTION_VIEW)
                .setDataAndType(uri, "application/vnd.android.package-archive")
                .addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION or Intent.FLAG_ACTIVITY_NEW_TASK))
        } catch (e: Exception) {
            Toast.makeText(a, "Không mở được trình cài đặt: ${e.message}", Toast.LENGTH_LONG).show()
        }
    }

    /** Tải (có thanh tiến trình) rồi mở trình cài đặt của Android. */
    private fun downloadAndInstall(a: Activity, r: Release) {
        val f = apkFile(a, r)
        if (f.exists() && f.length() > 100_000) { install(a, f); return }
        val bar = ProgressBar(a, null, android.R.attr.progressBarStyleHorizontal).apply { max = 100 }
        val text = a.label("Đang tải v${r.version}…", 14f, C.muted)
        val box = a.vbox().apply { setPadding(a.dp(24), a.dp(16), a.dp(24), a.dp(8)); addView(text); addView(bar, a.lp(top = 10)) }
        val dlg = AlertDialog.Builder(a).setTitle("🐱 Đang cập nhật Gachimi").setView(box).setCancelable(false).show()
        thread {
            val result = try { Result.success(download(a, r) { p -> main.post { bar.progress = p; text.text = "Đang tải v${r.version}… $p%" } }) }
                         catch (e: Exception) { Result.failure(e) }
            main.post {
                try { dlg.dismiss() } catch (_: Exception) { }
                if (a.isFinishing || a.isDestroyed) return@post
                result.onSuccess { install(a, it) }
                    .onFailure { Toast.makeText(a, "Tải không thành công: ${it.message}. Kiểm tra Internet rồi thử lại.", Toast.LENGTH_LONG).show() }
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
        val ready = apkFile(a, r).let { it.exists() && it.length() > 100_000 }
        AlertDialog.Builder(a)
            .setTitle("🐱 Có bản Gachimi mới: v${r.version}")
            .setMessage("Bạn đang dùng v${current(a)}." + (if (ready) " Bản mới đã tải sẵn." else "") +
                "\n\n$notes\n\nBấm \"Cập nhật\" rồi chọn \"Cài đặt\" ở màn hình Android hiện ra. Dữ liệu và máy tính đã lưu được giữ nguyên.")
            .setPositiveButton("Cập nhật") { _, _ -> downloadAndInstall(a, r) }
            .setNeutralButton("Bỏ qua bản này") { _, _ ->
                a.getSharedPreferences("phonelink", Context.MODE_PRIVATE).edit().putString("upd_skip", r.version).apply()
            }
            .setNegativeButton("Để sau", null)
            .show()
    }
}
