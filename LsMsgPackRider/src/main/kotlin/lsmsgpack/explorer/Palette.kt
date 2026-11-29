package lsmsgpack.explorer

import com.intellij.openapi.util.IconLoader
import com.intellij.ui.JBColor
import com.intellij.util.ui.JBFont
import com.intellij.util.ui.JBUI
import com.intellij.util.ui.UIUtil
import java.awt.Color
import java.awt.Component
import java.awt.Font
import java.awt.Graphics
import java.awt.Graphics2D
import java.awt.RenderingHints
import java.awt.image.BufferedImage
import javax.swing.Icon

/**
 * The colors the explorer chooses itself, light and dark (JBColor follows the IDE's theme): those of the cross-platform explorer's Palette.
 */
object Palette {
  /** The bytes holding the type of a value and its length (the VS Code explorer's red and blue) */
  val TypeByte = JBColor(0xe51400, 0xf14c4c)
  val LengthByte = JBColor(0x1a85ff, 0x3794ff)

  /** The background of the selected bytes */
  val Selection = JBColor(0xc6efce, 0x2e5a3c)
  val HexOffset = JBColor(0x808080, 0x858585)
  val HexText = JBColor(0x696969, 0xa0a0a0)

  /** The background of a category in the property lists */
  val Header = JBColor(0xeeeeee, 0x333337)
  val Caption = JBColor(0x666666, 0x9d9d9d)
  val Error = JBColor(0xc00000, 0xf14c4c)

  /** Items of the indexed schema (the VS Code explorer's namespace color) */
  val Schema = JBColor(0x4f76ac, 0x6f9fd8)
}

/**
 * The explorer's icon (the Explore icon of the other explorers: an item tree under a magnifier), light and dark (the _dark.svg files).
 * META-INF/pluginIcon.svg is the same drawing at 40x40 for the plugin list.
 */
object ExplorerIcons {
  @JvmField val Explorer: Icon = IconLoader.getIcon("/icons/explorer.svg", ExplorerIcons::class.java)
  @JvmField val ToolWindow: Icon = IconLoader.getIcon("/icons/toolWindow.svg", ExplorerIcons::class.java)
  @JvmField val Plugin: Icon = IconLoader.getIcon("/META-INF/pluginIcon.svg", ExplorerIcons::class.java)
}

/**
 * The badges of the trees: a short text on a color per kind (the VS Code explorer's texts and colors), white on the color is readable in both themes.
 * A value of which only the ends were kept gets an ellipsis.
 */
class BadgeIcon private constructor(private val text: String, private val color: Color?) : Icon {
  private fun font(): Font = JBFont.label().deriveFont(Font.PLAIN, JBUI.scaleFontSize(10f).toFloat())

  override fun getIconWidth(): Int {
    val metrics = Measure.getFontMetrics(font())
    return maxOf(JBUI.scale(26), metrics.stringWidth(text) + JBUI.scale(6)) + JBUI.scale(3)
  }

  override fun getIconHeight(): Int = JBUI.scale(14)

  override fun paintIcon(c: Component?, g: Graphics, x: Int, y: Int) {
    val g2 = g.create() as Graphics2D
    try {
      g2.setRenderingHint(RenderingHints.KEY_ANTIALIASING, RenderingHints.VALUE_ANTIALIAS_ON)
      g2.setRenderingHint(RenderingHints.KEY_TEXT_ANTIALIASING, RenderingHints.VALUE_TEXT_ANTIALIAS_ON)
      val width = iconWidth - JBUI.scale(3)
      val height = iconHeight
      if (color != null) {
        g2.color = color
        g2.fillRoundRect(x, y, width, height, JBUI.scale(4), JBUI.scale(4))
      }
      g2.font = font()
      val metrics = g2.fontMetrics
      g2.color = if (color != null) Color.WHITE else UIUtil.getLabelDisabledForeground()
      g2.drawString(text, x + (width - metrics.stringWidth(text)) / 2, y + (height - metrics.height) / 2 + metrics.ascent)
    } finally {
      g2.dispose()
    }
  }

  companion object {
    private val Measure: Graphics2D = BufferedImage(1, 1, BufferedImage.TYPE_INT_ARGB).createGraphics()
    private val Cache = HashMap<String, BadgeIcon>()

    private val Kinds: Map<String, Pair<String, Int?>> = mapOf(
      "nil" to ("nil" to 0x777777),
      "bool" to ("bool" to 0x8a6d00),
      "int" to ("123" to 0x2b7a3d),
      "float" to ("1.5" to 0x1f7a6b),
      "bin" to ("bin" to 0x6d4c9f),
      "str" to ("abc" to 0xa3541a),
      "array" to ("[ ]" to 0x2f5fa8),
      "map" to ("{ }" to 0x7a3a8a),
      "entry" to ("k:v" to 0x5a5aa0),
      "ext" to ("ext" to 0x8a3a3a),
      "error" to ("!" to 0xc42b1c),
      "root" to ("root" to 0x444444),
      "index" to ("idx" to 0x8a5a1a),
      "tail" to ("tail" to 0x6a5a3a),
      "sidecar" to ("side" to 0x5a6a3a),
      "message" to ("hub" to 0x3a5a8a), // SignalR
      "prefix" to ("len" to 0x4a4a6a),
      "handshake" to ("json" to 0x4a4a6a),
      "compressed" to ("lz4" to 0x3a6a6a), // an LZ4 compressed body
      "limit" to ("…" to null))

    /** The badge of a kind ([ItemModel.kind], [ObjectModel.kind]). */
    @Synchronized
    fun of(kind: String, truncated: Boolean = false): BadgeIcon {
      val key = if (truncated) "$kind…" else kind
      return Cache.getOrPut(key) {
        val (text, rgb) = Kinds[kind] ?: ("?" to 0x555555)
        BadgeIcon(if (truncated) "$text…" else text, rgb?.let { Color(it) })
      }
    }
  }
}

/** A tooltip of plain text with line breaks (Swing shows a plain tooltip on one line). */
fun htmlTip(text: String?): String? {
  if (text.isNullOrEmpty())
    return null
  return "<html>" + com.intellij.openapi.util.text.StringUtil.escapeXmlEntities(text).replace("\n", "<br>") + "</html>"
}
