package com.phonelink.app

import android.content.Context
import android.graphics.Canvas
import android.graphics.Paint
import android.graphics.RectF
import android.view.HapticFeedbackConstants
import android.view.MotionEvent
import android.view.View
import kotlin.math.hypot
import kotlin.math.max

/**
 * Touchpad: 1 ngón di chuột, chạm = click trái, 2 ngón cuộn / chạm = click phải,
 * 3 ngón chạm = click giữa, chạm đúp rồi giữ = kéo thả.
 */
class TouchpadView(ctx: Context) : View(ctx) {
    interface Listener {
        fun onMove(dx: Float, dy: Float)
        fun onScroll(dx: Float, dy: Float)
        fun onClick(bit: Int)
        fun onPress(bit: Int, down: Boolean)
    }

    var listener: Listener? = null

    private val bgPaint = Paint(Paint.ANTI_ALIAS_FLAG).apply { color = C.card }
    private val borderPaint = Paint(Paint.ANTI_ALIAS_FLAG).apply { color = C.line; style = Paint.Style.STROKE; strokeWidth = ctx.dp(1).toFloat() }
    private val dotPaint = Paint(Paint.ANTI_ALIAS_FLAG).apply { color = 0x18FFFFFF }
    private val hintPaint = Paint(Paint.ANTI_ALIAS_FLAG).apply { color = C.muted; textSize = ctx.dp(12).toFloat(); textAlign = Paint.Align.CENTER }
    private val rect = RectF()
    private var dragging = false

    private var t0 = 0L
    private var maxPointers = 0
    private var dist = 0f
    private var lastX = 0f
    private var lastY = 0f
    private var lastCount = 0
    private var lastTapEnd = 0L
    private val tapSlop = ctx.dp(10).toFloat()

    override fun onDraw(canvas: Canvas) {
        val r = context.dp(16).toFloat()
        rect.set(0f, 0f, width.toFloat(), height.toFloat())
        bgPaint.color = C.card
        canvas.drawRoundRect(rect, r, r, bgPaint)
        val step = context.dp(22)
        var y = step / 2
        while (y < height) {
            var x = step / 2
            while (x < width) { canvas.drawCircle(x.toFloat(), y.toFloat(), context.dp(1).toFloat(), dotPaint); x += step }
            y += step
        }
        borderPaint.color = if (dragging) C.accent else C.line
        rect.inset(1f, 1f)
        canvas.drawRoundRect(rect, r, r, borderPaint)
        canvas.drawText("1 ngón: di chuột · chạm: click · 2 ngón: cuộn / chuột phải", width / 2f, height - context.dp(28f).toFloat(), hintPaint)
        canvas.drawText("chạm đúp rồi giữ để kéo thả", width / 2f, height - context.dp(12f).toFloat(), hintPaint)
    }

    private fun avg(e: MotionEvent, skip: Int = -1): Pair<Float, Float> {
        var x = 0f; var y = 0f; var n = 0
        for (i in 0 until e.pointerCount) if (i != skip) { x += e.getX(i); y += e.getY(i); n++ }
        return if (n == 0) 0f to 0f else x / n to y / n
    }

    override fun onTouchEvent(e: MotionEvent): Boolean {
        val now = System.currentTimeMillis()
        when (e.actionMasked) {
            MotionEvent.ACTION_DOWN -> {
                parent?.requestDisallowInterceptTouchEvent(true)
                t0 = now; maxPointers = 1; dist = 0f
                if (now - lastTapEnd < 280) { dragging = true; listener?.onPress(1, true); invalidate() }
                val (x, y) = avg(e); lastX = x; lastY = y; lastCount = 1
            }
            MotionEvent.ACTION_POINTER_DOWN -> {
                maxPointers = max(maxPointers, e.pointerCount)
                val (x, y) = avg(e); lastX = x; lastY = y; lastCount = e.pointerCount
            }
            MotionEvent.ACTION_POINTER_UP -> {
                val (x, y) = avg(e, e.actionIndex); lastX = x; lastY = y; lastCount = e.pointerCount - 1
            }
            MotionEvent.ACTION_MOVE -> {
                val (x, y) = avg(e)
                if (e.pointerCount != lastCount) { lastX = x; lastY = y; lastCount = e.pointerCount; return true }
                val dx = x - lastX; val dy = y - lastY
                lastX = x; lastY = y
                dist += hypot(dx, dy)
                if (e.pointerCount == 1) listener?.onMove(dx, dy) else listener?.onScroll(dx, dy)
            }
            MotionEvent.ACTION_UP, MotionEvent.ACTION_CANCEL -> {
                val tap = dist < tapSlop && now - t0 < 280 && e.actionMasked == MotionEvent.ACTION_UP
                if (dragging) {
                    dragging = false; invalidate()
                    listener?.onPress(1, false)
                    lastTapEnd = 0
                } else if (tap) {
                    when (maxPointers) {
                        1 -> { listener?.onClick(1); lastTapEnd = now }
                        2 -> listener?.onClick(2)
                        else -> listener?.onClick(4)
                    }
                    performHapticFeedback(HapticFeedbackConstants.VIRTUAL_KEY)
                }
            }
        }
        return true
    }
}
