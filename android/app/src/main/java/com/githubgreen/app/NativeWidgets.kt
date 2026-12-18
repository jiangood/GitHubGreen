package com.githubgreen.app

import android.animation.ValueAnimator
import android.content.Context
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.LinearGradient
import android.graphics.Paint
import android.graphics.RectF
import android.graphics.Shader
import android.util.AttributeSet
import android.view.View
import android.view.ViewGroup
import android.view.animation.LinearInterpolator

/** Rounded-square brand mark drawn natively (no bitmap/vector asset required). */
internal class LogoView(context: Context) : View(context) {
    private val fillPaint = Paint(Paint.ANTI_ALIAS_FLAG)
    private val strokePaint = Paint(Paint.ANTI_ALIAS_FLAG).apply {
        style = Paint.Style.STROKE
        strokeCap = Paint.Cap.ROUND
        color = 0xFF04220F.toInt()
    }

    override fun onDraw(canvas: Canvas) {
        val w = width.toFloat()
        val h = height.toFloat()
        if (w <= 0f || h <= 0f) return
        val radius = w * 0.27f
        fillPaint.shader = LinearGradient(
            0f, 0f, w, h,
            intArrayOf(0xFF86EFAC.toInt(), 0xFF34D399.toInt(), 0xFF16A34A.toInt()),
            floatArrayOf(0f, 0.55f, 1f),
            Shader.TileMode.CLAMP,
        )
        canvas.drawRoundRect(RectF(0f, 0f, w, h), radius, radius, fillPaint)
        strokePaint.strokeWidth = w * 0.086f
        val pad = w * 0.22f
        val oval = RectF(pad, pad, w - pad, h - pad)
        canvas.drawArc(oval, -55f, 290f, false, strokePaint)
        val cy = h * 0.52f
        canvas.drawLine(w * 0.74f, cy, w * 0.43f, cy, strokePaint)
    }
}

/** Status dot with an optional soft halo (approximates CSS box-shadow). */
internal class DotView(context: Context) : View(context) {
    private val paint = Paint(Paint.ANTI_ALIAS_FLAG)
    private var dotColor: Int = Palette.MUTED_DOT
    private var haloColor: Int = Color.TRANSPARENT

    fun setColors(dot: Int, halo: Int = Color.TRANSPARENT) {
        if (dotColor != dot || haloColor != halo) {
            dotColor = dot
            haloColor = halo
            invalidate()
        }
    }

    override fun onDraw(canvas: Canvas) {
        val cx = width / 2f
        val cy = height / 2f
        val radius = minOf(width, height) / 2f
        if (Color.alpha(haloColor) > 0) {
            paint.color = haloColor
            canvas.drawCircle(cx, cy, radius, paint)
            paint.color = dotColor
            canvas.drawCircle(cx, cy, radius * 0.62f, paint)
        } else {
            paint.color = dotColor
            canvas.drawCircle(cx, cy, radius, paint)
        }
    }
}

/** Slim progress bar with optional indeterminate sliding block and gradient fill. */
internal class BarView(context: Context) : View(context) {
    private val trackPaint = Paint(Paint.ANTI_ALIAS_FLAG)
    private val fillPaint = Paint(Paint.ANTI_ALIAS_FLAG)
    private var progress = 0f
    private var indeterminate = false
    private var animT = 0f
    private var animator: ValueAnimator? = null
    private var colors: IntArray = intArrayOf(
        0xFF16A34A.toInt(),
        0xFF4ADE80.toInt(),
        0xFFA7F3D0.toInt(),
    )

    var trackColor: Int = Color.argb(26, 163, 230, 180)
        set(value) {
            if (field != value) {
                field = value
                trackPaint.color = value
                invalidate()
            }
        }

    init {
        trackPaint.color = trackColor
    }

    fun setBarColors(newColors: IntArray) {
        if (!colors.contentEquals(newColors)) {
            colors = newColors.copyOf()
            invalidate()
        }
    }

    fun setProgress(value: Float) {
        val clamped = value.coerceIn(0f, 1f)
        if (progress != clamped) {
            progress = clamped
            invalidate()
        }
    }

    fun setIndeterminate(value: Boolean) {
        if (indeterminate == value) return
        indeterminate = value
        animT = 0f
        if (value) startAnimator() else stopAnimator()
        invalidate()
    }

    private fun startAnimator() {
        if (animator != null || !isAttachedToWindow) return
        animator = ValueAnimator.ofFloat(0f, 1f).apply {
            duration = 1250L
            repeatCount = ValueAnimator.INFINITE
            interpolator = LinearInterpolator()
            addUpdateListener {
                animT = it.animatedValue as Float
                invalidate()
            }
            start()
        }
    }

    private fun stopAnimator() {
        animator?.cancel()
        animator = null
    }

    override fun onAttachedToWindow() {
        super.onAttachedToWindow()
        if (indeterminate) startAnimator()
    }

    override fun onDetachedFromWindow() {
        stopAnimator()
        super.onDetachedFromWindow()
    }

    override fun onDraw(canvas: Canvas) {
        val w = width.toFloat()
        val h = height.toFloat()
        if (w <= 0f || h <= 0f) return
        val radius = h / 2f
        if (Color.alpha(trackColor) > 0) {
            canvas.drawRoundRect(0f, 0f, w, h, radius, radius, trackPaint)
        }
        if (indeterminate) {
            val segW = w * 0.34f
            val x = -segW + animT * (w + segW)
            canvas.save()
            canvas.clipRect(x, 0f, x + segW, h)
            fillPaint.shader = LinearGradient(0f, 0f, w, 0f, colors, null, Shader.TileMode.CLAMP)
            canvas.drawRoundRect(0f, 0f, w, h, radius, radius, fillPaint)
            canvas.restore()
        } else if (progress > 0f) {
            val fillW = w * progress
            canvas.save()
            canvas.clipRect(0f, 0f, fillW, h)
            fillPaint.shader = LinearGradient(0f, 0f, w, 0f, colors, null, Shader.TileMode.CLAMP)
            canvas.drawRoundRect(0f, 0f, w, h, radius, radius, fillPaint)
            canvas.restore()
        }
    }
}

/** Minimal wrapping layout used for badges and mirror chips. */
internal class FlowLayout(context: Context) : ViewGroup(context) {
    override fun onMeasure(widthMeasureSpec: Int, heightMeasureSpec: Int) {
        val widthMode = View.MeasureSpec.getMode(widthMeasureSpec)
        val widthSize = View.MeasureSpec.getSize(widthMeasureSpec)
        val maxWidth = if (widthMode == View.MeasureSpec.UNSPECIFIED) {
            Int.MAX_VALUE
        } else {
            widthSize - paddingLeft - paddingRight
        }
        var lineWidth = 0
        var lineHeight = 0
        var totalHeight = 0
        var widestLine = 0
        for (i in 0 until childCount) {
            val child = getChildAt(i)
            if (child.visibility == GONE) continue
            measureChildWithMargins(child, widthMeasureSpec, 0, heightMeasureSpec, 0)
            val lp = child.layoutParams as ViewGroup.MarginLayoutParams
            val childW = child.measuredWidth + lp.leftMargin + lp.rightMargin
            val childH = child.measuredHeight + lp.topMargin + lp.bottomMargin
            if (lineWidth > 0 && lineWidth + childW > maxWidth) {
                totalHeight += lineHeight
                widestLine = maxOf(widestLine, lineWidth)
                lineWidth = 0
                lineHeight = 0
            }
            lineWidth += childW
            lineHeight = maxOf(lineHeight, childH)
        }
        totalHeight += lineHeight
        widestLine = maxOf(widestLine, lineWidth)
        val measuredWidth = when (widthMode) {
            View.MeasureSpec.EXACTLY -> widthSize
            View.MeasureSpec.AT_MOST -> minOf(widthSize, widestLine + paddingLeft + paddingRight)
            else -> widestLine + paddingLeft + paddingRight
        }
        setMeasuredDimension(measuredWidth, resolveSize(totalHeight + paddingTop + paddingBottom, heightMeasureSpec))
    }

    override fun onLayout(changed: Boolean, l: Int, t: Int, r: Int, b: Int) {
        val leftEdge = paddingLeft
        val rightEdge = width - paddingRight
        var x = leftEdge
        var y = paddingTop
        var lineHeight = 0
        for (i in 0 until childCount) {
            val child = getChildAt(i)
            if (child.visibility == GONE) continue
            val lp = child.layoutParams as ViewGroup.MarginLayoutParams
            val childW = child.measuredWidth + lp.leftMargin + lp.rightMargin
            val childH = child.measuredHeight + lp.topMargin + lp.bottomMargin
            if (x > leftEdge && x + childW > rightEdge) {
                x = leftEdge
                y += lineHeight
                lineHeight = 0
            }
            val childLeft = x + lp.leftMargin
            val childTop = y + lp.topMargin
            child.layout(childLeft, childTop, childLeft + child.measuredWidth, childTop + child.measuredHeight)
            x += childW
            lineHeight = maxOf(lineHeight, childH)
        }
    }

    override fun generateDefaultLayoutParams(): ViewGroup.LayoutParams =
        ViewGroup.MarginLayoutParams(ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT)

    override fun generateLayoutParams(attrs: AttributeSet?): ViewGroup.LayoutParams =
        ViewGroup.MarginLayoutParams(context, attrs)

    override fun generateLayoutParams(p: ViewGroup.LayoutParams): ViewGroup.LayoutParams =
        ViewGroup.MarginLayoutParams(p)

    override fun checkLayoutParams(p: ViewGroup.LayoutParams?): Boolean =
        p is ViewGroup.MarginLayoutParams
}
