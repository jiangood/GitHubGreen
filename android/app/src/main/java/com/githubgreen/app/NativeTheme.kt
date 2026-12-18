package com.githubgreen.app

import android.content.Context
import android.content.res.ColorStateList
import android.graphics.Color
import android.graphics.Typeface
import android.graphics.drawable.Drawable
import android.graphics.drawable.GradientDrawable
import android.graphics.drawable.RippleDrawable
import android.util.TypedValue
import android.widget.LinearLayout
import android.widget.TextView

internal object Palette {
    const val BG = 0xFF06100C.toInt()
    const val SURFACE = 0xFF0E1D17.toInt()
    const val SURFACE_CODE = 0xFF07140F.toInt()
    const val TEXT = 0xFFEFFDF5.toInt()
    const val TEXT2 = 0xFFB8D4C4.toInt()
    const val MUTED = 0xFF8EAB9C.toInt()
    const val FAINT = 0xFF78988A.toInt()
    const val ACCENT = 0xFF34D399.toInt()
    const val ACCENT2 = 0xFF22C55E.toInt()
    const val ACCENT3 = 0xFF86EFAC.toInt()
    const val ACCENT_INK = 0xFF04220F.toInt()
    const val WARN = 0xFFFBBF24.toInt()
    const val DANGER = 0xFFF87171.toInt()
    val BORDER = Color.argb(31, 163, 230, 180)
    val BORDER_STRONG = Color.argb(56, 163, 230, 180)
    val DIVIDER = Color.argb(18, 163, 230, 180)
    const val PLACEHOLDER = 0xFF5F7F70.toInt()
    const val MUTED_DOT = 0xFF64748B.toInt()
}

internal fun Context.dp(value: Float): Int =
    (value * resources.displayMetrics.density + 0.5f).toInt()

internal fun Context.dp(value: Int): Int = dp(value.toFloat())

internal fun Context.shape(
    fill: Int = Color.TRANSPARENT,
    radiusDp: Float,
    strokeColor: Int? = null,
    strokeDp: Float = 1f,
    gradient: IntArray? = null,
    orientation: GradientDrawable.Orientation = GradientDrawable.Orientation.TOP_BOTTOM,
): GradientDrawable {
    val drawable = if (gradient != null) {
        GradientDrawable(orientation, gradient)
    } else {
        GradientDrawable().apply { setColor(fill) }
    }
    drawable.cornerRadius = dp(radiusDp).toFloat()
    if (strokeColor != null) drawable.setStroke(dp(strokeDp), strokeColor)
    return drawable
}

internal fun Context.ripple(
    content: Drawable,
    rippleColor: Int = Color.argb(42, 255, 255, 255),
): Drawable = RippleDrawable(ColorStateList.valueOf(rippleColor), content, null)

internal fun Context.textView(
    value: String,
    sizeSp: Float,
    color: Int,
    bold: Boolean = false,
    medium: Boolean = false,
    mono: Boolean = false,
    lineSpacingMult: Float = 1f,
): TextView = TextView(this).apply {
    text = value
    setTextSize(TypedValue.COMPLEX_UNIT_SP, sizeSp)
    setTextColor(color)
    includeFontPadding = false
    typeface = when {
        mono -> Typeface.create(Typeface.MONOSPACE, if (bold) Typeface.BOLD else Typeface.NORMAL)
        bold -> Typeface.create("sans-serif", Typeface.BOLD)
        medium -> Typeface.create("sans-serif-medium", Typeface.NORMAL)
        else -> Typeface.create("sans-serif", Typeface.NORMAL)
    }
    setLineSpacing(0f, lineSpacingMult)
}

internal fun TextView.setTextIfChanged(value: CharSequence) {
    if (text.toString() != value.toString()) text = value
}

internal fun TextView.setCompoundIcon(
    resId: Int?,
    tint: Int,
    sizeDp: Float = 16f,
    gapDp: Float = 7f,
) {
    if (resId == null) {
        setCompoundDrawables(null, null, null, null)
        return
    }
    val drawable = context.getDrawable(resId)?.mutate()
    if (drawable != null) {
        drawable.setTint(tint)
        val px = context.dp(sizeDp)
        drawable.setBounds(0, 0, px, px)
    }
    setCompoundDrawables(drawable, null, null, null)
    compoundDrawablePadding = context.dp(gapDp)
}

internal fun linearParams(
    width: Int,
    height: Int,
    weight: Float = 0f,
    left: Int = 0,
    top: Int = 0,
    right: Int = 0,
    bottom: Int = 0,
): LinearLayout.LayoutParams = LinearLayout.LayoutParams(width, height, weight).apply {
    setMargins(left, top, right, bottom)
}

