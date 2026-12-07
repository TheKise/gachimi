package com.phonelink.app

import android.annotation.SuppressLint
import android.app.Activity
import android.app.AlertDialog
import android.content.ClipData
import android.content.ClipboardManager
import android.content.Intent
import android.net.Uri
import android.os.Bundle
import android.view.KeyEvent
import android.view.WindowManager
import android.webkit.JavascriptInterface
import android.webkit.ValueCallback
import android.webkit.WebChromeClient
import android.webkit.WebResourceError
import android.webkit.WebResourceRequest
import android.webkit.WebView
import android.webkit.WebViewClient

/** Điều khiển qua Wi-Fi: hiển thị giao diện điều khiển từ máy tính, thêm các tính năng của điện thoại. */
class ControlActivity : Activity() {
    private lateinit var web: WebView
    private lateinit var pc: Pc
    private var fileCallback: ValueCallback<Array<Uri>>? = null
    private var errorShown = false

    @SuppressLint("SetJavaScriptEnabled")
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        pc = Prefs.load(this) ?: run { finish(); return }
        window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)

        web = WebView(this)
        web.setBackgroundColor(C.bg)
        web.settings.javaScriptEnabled = true
        web.settings.domStorageEnabled = true
        web.addJavascriptInterface(Bridge(), "PhoneLinkApp")

        web.webViewClient = object : WebViewClient() {
            override fun shouldOverrideUrlLoading(view: WebView, request: WebResourceRequest): Boolean {
                val u = request.url
                if (u.host == pc.host) return false
                // Link ngoài: mở bằng trình duyệt
                try { startActivity(Intent(Intent.ACTION_VIEW, u)) } catch (_: Exception) { }
                return true
            }

            override fun onReceivedError(view: WebView, request: WebResourceRequest, error: WebResourceError) {
                if (request.isForMainFrame) showError()
            }

            override fun onPageFinished(view: WebView, url: String) { errorShown = false }
        }

        web.webChromeClient = object : WebChromeClient() {
            override fun onShowFileChooser(view: WebView, callback: ValueCallback<Array<Uri>>, params: FileChooserParams): Boolean {
                fileCallback?.onReceiveValue(null)
                fileCallback = callback
                val pick = Intent(Intent.ACTION_GET_CONTENT)
                    .addCategory(Intent.CATEGORY_OPENABLE)
                    .setType("*/*")
                    .putExtra(Intent.EXTRA_ALLOW_MULTIPLE, true)
                return try {
                    @Suppress("DEPRECATION")
                    startActivityForResult(Intent.createChooser(pick, "Chọn file gửi sang máy tính"), REQ_FILE)
                    true
                } catch (_: Exception) {
                    fileCallback = null
                    false
                }
            }
        }

        setContentView(web)
        load()
    }

    private var pausedAt = 0L
    @Volatile private var resolving = false

    override fun onResume() {
        super.onResume()
        Updater.onResume(this)
        // Quay lại app sau một lúc: kiểm tra máy tính còn ở địa chỉ cũ không, đổi IP thì tự tìm lại
        if (pausedAt != 0L && System.currentTimeMillis() - pausedAt > 3000) relocate(reloadAlways = false)
    }

    override fun onPause() {
        Updater.onPause(this)
        pausedAt = System.currentTimeMillis()
        super.onPause()
    }

    private fun relocate(reloadAlways: Boolean) {
        if (resolving) return
        resolving = true
        Thread {
            val r = Api.resolve(this, pc)
            runOnUiThread {
                resolving = false
                if (isFinishing) return@runOnUiThread
                when (r) {
                    is Api.Resolve.Ok -> {
                        val moved = r.pc.host != pc.host || r.pc.port != pc.port
                        pc = r.pc
                        if (moved || reloadAlways) { errorShown = false; load() }
                    }
                    Api.Resolve.NeedPin -> finish() // máy tính đã quên điện thoại → về màn hình chính nhập PIN
                    Api.Resolve.NotFound -> if (reloadAlways) showError()
                }
            }
        }.start()
    }

    private fun load() {
        web.loadUrl("${pc.base}/?pin=${Uri.encode(pc.pin)}&name=${Uri.encode(Prefs.deviceName(this))}&app=1")
    }

    private fun showError() {
        if (errorShown || isFinishing) return
        errorShown = true
        AlertDialog.Builder(this)
            .setTitle("Mất kết nối")
            .setMessage("Không kết nối được tới ${pc.name} (${pc.host}). Kiểm tra app Gachimi trên máy tính và Wi-Fi.")
            .setCancelable(false)
            .setPositiveButton("Thử lại") { _, _ -> errorShown = false; relocate(reloadAlways = true) }
            .setNegativeButton("Quay lại") { _, _ -> finish() }
            .show()
    }

    @Deprecated("Deprecated in Java")
    override fun onActivityResult(requestCode: Int, resultCode: Int, data: Intent?) {
        if (requestCode != REQ_FILE) { super.onActivityResult(requestCode, resultCode, data); return }
        val uris = mutableListOf<Uri>()
        if (resultCode == RESULT_OK && data != null) {
            val clip = data.clipData
            if (clip != null) for (i in 0 until clip.itemCount) uris.add(clip.getItemAt(i).uri)
            else data.data?.let { uris.add(it) }
        }
        fileCallback?.onReceiveValue(if (uris.isEmpty()) null else uris.toTypedArray())
        fileCallback = null
    }

    // Phím âm lượng → chuyển slide (PageUp / PageDown)
    override fun onKeyDown(keyCode: Int, event: KeyEvent): Boolean {
        if (Prefs.volumeKeys(this) && (keyCode == KeyEvent.KEYCODE_VOLUME_UP || keyCode == KeyEvent.KEYCODE_VOLUME_DOWN)) {
            val vk = if (keyCode == KeyEvent.KEYCODE_VOLUME_UP) 33 else 34
            web.evaluateJavascript("window.send && send({t:'keys',vks:[$vk]})", null)
            return true
        }
        return super.onKeyDown(keyCode, event)
    }

    override fun onKeyUp(keyCode: Int, event: KeyEvent): Boolean {
        if (Prefs.volumeKeys(this) && (keyCode == KeyEvent.KEYCODE_VOLUME_UP || keyCode == KeyEvent.KEYCODE_VOLUME_DOWN)) return true
        return super.onKeyUp(keyCode, event)
    }

    override fun onDestroy() {
        if (::web.isInitialized) web.destroy()
        super.onDestroy()
    }

    /** Cho trang web dùng clipboard của điện thoại. */
    inner class Bridge {
        private val cm get() = getSystemService(ClipboardManager::class.java)

        @JavascriptInterface
        fun copy(s: String) {
            runOnUiThread { cm.setPrimaryClip(ClipData.newPlainText("Gachimi", s)) }
        }

        @JavascriptInterface
        fun paste(): String = try { cm.primaryClip?.getItemAt(0)?.coerceToText(this@ControlActivity)?.toString() ?: "" } catch (_: Exception) { "" }
    }

    companion object { const val REQ_FILE = 7 }
}
