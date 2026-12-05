package com.phonelink.app

import android.app.Activity
import android.content.Intent
import android.net.Uri
import android.os.Build
import android.os.Bundle
import android.os.Handler
import android.os.Looper
import android.os.Parcelable
import android.widget.LinearLayout
import android.widget.ProgressBar
import android.widget.TextView
import android.widget.Toast
import org.json.JSONObject

/** Nhận nội dung từ nút "Chia sẻ" của Android và gửi sang máy tính đã lưu. */
class ShareActivity : Activity() {
    private lateinit var pc: Pc
    private lateinit var status: TextView
    private lateinit var bar: ProgressBar
    private lateinit var actions: LinearLayout

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        pc = Prefs.load(this) ?: run {
            Toast.makeText(this, "Hãy mở PhoneLink và kết nối máy tính trước", Toast.LENGTH_LONG).show()
            startActivity(Intent(this, MainActivity::class.java))
            finish()
            return
        }

        val root = vbox().apply {
            background = rounded(C.card, 18)
            setPadding(dp(18), dp(18), dp(18), dp(18))
            minimumWidth = (resources.displayMetrics.widthPixels * 0.85).toInt()
        }
        root.addView(label("Gửi sang ${pc.name}", 18f, bold = true))
        status = label("", 14f, C.muted)
        root.addView(status, lp(top = 8))
        bar = ProgressBar(this, null, android.R.attr.progressBarStyleHorizontal).apply { max = 1000; visibility = android.view.View.GONE }
        root.addView(bar, lp(top = 10))
        actions = vbox()
        root.addView(actions, lp(top = 6))
        setContentView(root)

        val uris = streamUris(intent)
        val text = intent.getCharSequenceExtra(Intent.EXTRA_TEXT)?.toString()
        when {
            uris.isNotEmpty() -> uploadAll(uris)
            !text.isNullOrBlank() -> textActions(text)
            else -> { status.text = "Không có gì để gửi."; addClose() }
        }
    }

    @Suppress("DEPRECATION")
    private fun streamUris(i: Intent): List<Uri> = when (i.action) {
        Intent.ACTION_SEND -> listOfNotNull(
            if (Build.VERSION.SDK_INT >= 33) i.getParcelableExtra(Intent.EXTRA_STREAM, Uri::class.java)
            else i.getParcelableExtra<Parcelable>(Intent.EXTRA_STREAM) as? Uri
        )
        Intent.ACTION_SEND_MULTIPLE ->
            (if (Build.VERSION.SDK_INT >= 33) i.getParcelableArrayListExtra(Intent.EXTRA_STREAM, Uri::class.java)
            else i.getParcelableArrayListExtra<Uri>(Intent.EXTRA_STREAM)) ?: emptyList()
        else -> emptyList()
    }

    private fun uploadAll(uris: List<Uri>) {
        bar.visibility = android.view.View.VISIBLE
        Thread {
            var done = 0
            for ((idx, uri) in uris.withIndex()) {
                val (name, _) = Api.displayName(this, uri)
                try {
                    Api.upload(this, pc, uri) { sent, total ->
                        runOnUiThread {
                            val pct = if (total > 0) (sent * 1000 / total).toInt() else 0
                            bar.progress = pct
                            status.text = "Đang gửi ${idx + 1}/${uris.size}: $name" +
                                (if (total > 0) " (${pct / 10}%)" else " (${sent / 1024} KB)")
                        }
                    }
                    done++
                } catch (e: Exception) {
                    runOnUiThread {
                        bar.visibility = android.view.View.GONE
                        status.text = "Lỗi khi gửi $name:\n${e.message ?: "không kết nối được máy tính"}"
                        addClose()
                    }
                    return@Thread
                }
            }
            runOnUiThread {
                bar.progress = 1000
                status.text = "✓ Đã gửi $done file vào Downloads\\PhoneLink"
                Handler(Looper.getMainLooper()).postDelayed({ finish() }, 1300)
            }
        }.start()
    }

    private fun textActions(text: String) {
        val url = Regex("https?://\\S+").find(text)?.value
        status.text = if (text.length > 160) text.take(160) + "…" else text
        if (url != null) actions.addView(button("🌐 Mở link trên máy tính", primary = true) {
            run(JSONObject().put("t", "open").put("url", url), "Đã mở link trên máy tính")
        }, lp(top = 8))
        actions.addView(button("📋 Chép vào clipboard máy tính", primary = url == null) {
            run(JSONObject().put("t", "clip_set").put("s", text), "Đã chép vào clipboard máy tính")
        }, lp(top = 8))
        actions.addView(button("⌨️ Gõ lên máy tính") {
            run(JSONObject().put("t", "text").put("s", text), "Đã gõ lên máy tính")
        }, lp(top = 8))
        actions.addView(button("💬 Gửi tin nhắn") {
            run(JSONObject().put("t", "chat").put("s", text), "Đã gửi tin nhắn")
        }, lp(top = 8))
        addClose()
    }

    private fun run(json: JSONObject, okMsg: String) {
        status.text = "Đang gửi…"
        Thread {
            val ok = Api.cmd(this, pc, json)
            runOnUiThread {
                if (ok) { Toast.makeText(this, okMsg, Toast.LENGTH_SHORT).show(); finish() }
                else status.text = "Không gửi được. Kiểm tra app PhoneLink trên máy tính và Wi-Fi."
            }
        }.start()
    }

    private fun addClose() {
        actions.addView(button("Đóng") { finish() }, lp(top = 8))
    }
}
