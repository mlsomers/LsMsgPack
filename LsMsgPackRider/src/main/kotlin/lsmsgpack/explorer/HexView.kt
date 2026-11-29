package lsmsgpack.explorer

import com.intellij.openapi.editor.colors.EditorFontType
import com.intellij.util.ui.JBUI
import com.intellij.util.ui.UIUtil
import java.awt.Dimension
import java.awt.Font
import java.awt.FontMetrics
import java.awt.Graphics
import java.awt.Graphics2D
import java.awt.Rectangle
import java.awt.event.MouseAdapter
import java.awt.event.MouseEvent
import javax.swing.JComponent
import javax.swing.Scrollable
import javax.swing.SwingConstants
import javax.swing.ToolTipManager

/**
 * What a byte is (the VS Code explorer's classes): content, the type of a value (also the escapes of values of unknown length), a length, not part of the data.
 * Ranges sorted by their start instead of a role per byte: a file of 256 MiB would need as many bytes.
 */
class RoleMap(items: List<ItemModel>) {
  private val starts: LongArray
  private val ends: LongArray
  private val roles: ByteArray
  private val rootStart: Long
  private val rootEnd: Long
  private val hasRoot = items.isNotEmpty()

  init {
    val ranges = ArrayList<Triple<Long, Long, Byte>>()
    for (item in items) {
      if (item.typeBytes > 0 && item.offset >= 0) {
        ranges.add(Triple(item.offset, item.offset + item.typeBytes, Type))
        if (item.lengthBytes > 0)
          ranges.add(Triple(item.offset + item.typeBytes, item.offset + item.typeBytes + item.lengthBytes, Length))
      }
      if (item.endBytes > 0) {
        val end = item.offset + item.length
        ranges.add(Triple(end - item.endBytes, end, Type))
      }
    }
    ranges.sortBy { it.first } // stable: of ranges with the same start the inner item (later in the tree) comes last and wins
    starts = LongArray(ranges.size) { ranges[it].first }
    ends = LongArray(ranges.size) { ranges[it].second }
    roles = ByteArray(ranges.size) { ranges[it].third }
    val root = items.firstOrNull()
    rootStart = maxOf(0, root?.offset ?: 0)
    rootEnd = (root?.offset ?: 0) + maxOf(root?.length ?: 0, 0)
  }

  fun roleAt(offset: Long): Byte {
    if (hasRoot && (offset < rootStart || offset >= rootEnd))
      return Outside
    var low = 0
    var high = starts.size
    while (low < high) {
      val middle = (low + high) ushr 1
      if (starts[middle] <= offset)
        low = middle + 1
      else
        high = middle
    }
    // The last range starting at or before the offset, or the one before it (a range inside another one)
    for (i in low - 1 downTo maxOf(0, low - 2)) {
      if (offset < ends[i])
        return roles[i]
    }
    return Content
  }

  companion object {
    const val Content: Byte = 0
    const val Type: Byte = 1
    const val Length: Byte = 2
    const val Outside: Byte = 3
  }
}

/**
 * The hex view: per row the offset, 16 bytes in hex (type bytes red, length bytes blue, bytes outside the data gray, the selection green) and the same bytes as text,
 * or a row of dots for a part that was not kept. Only the rows on screen are read and painted (a file of 256 MiB is 16 million rows).
 * A click on a byte calls [byteClicked] with its offset in the data.
 */
class HexView : JComponent(), Scrollable {
  private var source: ByteSource = ArrayByteSource(ByteArray(0))
  private var layout = HexLayout(0, emptyList())
  private var dataLength = 0L
  private var roles = RoleMap(emptyList())
  private var selectionStart = -1L // offsets in the data
  private var selectionEnd = -1L
  private val row = ByteArray(16)

  /** The selected bytes (offsets in the data, -1 for none). */
  val selection: Pair<Long, Long> get() = selectionStart to selectionEnd

  /** A byte (or a part that was not kept) was clicked: its offset in the data. */
  var byteClicked: (Long) -> Unit = {}

  init {
    isOpaque = true
    isFocusable = true
    ToolTipManager.sharedInstance().registerComponent(this)
    addMouseListener(object : MouseAdapter() {
      override fun mousePressed(e: MouseEvent) {
        requestFocusInWindow()
        if (e.button != MouseEvent.BUTTON1)
          return
        val offset = offsetAt(e.x, e.y)
        if (offset >= 0)
          byteClicked(offset)
      }
    })
  }

  private fun hexFont(): Font = EditorFontType.getGlobalPlainFont()

  private fun metrics(): FontMetrics = getFontMetrics(hexFont())

  private val lineHeight: Int get() = metrics().height
  private val charWidth: Int get() = metrics().charWidth('0')

  /** The hex digits of the offsets: enough for the last one, at least 4. */
  private val digits: Int get() = maxOf(4, java.lang.Long.toHexString(maxOf(0, dataLength - 1)).length)

  private val padding: Int get() = JBUI.scale(4)

  fun setData(source: ByteSource, layout: HexLayout, length: Long, roles: RoleMap) {
    this.source = source
    this.layout = layout
    this.dataLength = length
    this.roles = roles
    selectionStart = -1
    selectionEnd = -1
    revalidate()
    repaint()
  }

  /** Marks bytes (an item, or all the bytes of an object: offsets in the data, -1 for none) and scrolls to the first one. */
  fun setSelection(start: Long, end: Long, scroll: Boolean) {
    selectionStart = start
    selectionEnd = end
    repaint()
    if (!scroll || start < 0 || layout.rows == 0)
      return
    val skip = layout.skippedAt(start)
    val first = if (skip >= 0) layout.rowOfSkipped(skip) else layout.rowOf(layout.toIndex(start))
    val height = lineHeight
    val target = Rectangle(0, first * height, 1, height)
    if (!visibleRect.contains(target)) {
      // A few rows above it in view, as far as the rows of the selection fit
      val rows = (layout.rowOf(layout.toIndex(end)) - first + 1).coerceIn(1, maxOf(1, visibleRect.height / height - 3))
      scrollRectToVisible(Rectangle(0, maxOf(0, first - 2) * height, 1, (rows + 3) * height))
    }
  }

  private fun columnOfByte(i: Int): Int = digits + 2 + 3 * i + (if (i > 7) 1 else 0)
  private fun columnOfText(): Int = digits + 2 + 49 + 2

  override fun getPreferredSize(): Dimension {
    val insets = insets
    return Dimension(padding * 2 + charWidth * (columnOfText() + 16) + insets.left + insets.right, maxOf(1, layout.rows) * lineHeight + insets.top + insets.bottom)
  }

  override fun paintComponent(g: Graphics) {
    val g2 = g as Graphics2D
    com.intellij.ide.ui.UISettings.setupAntialiasing(g2)
    val clip = g.clipBounds ?: Rectangle(0, 0, width, height)
    g.color = UIUtil.getListBackground()
    g.fillRect(clip.x, clip.y, clip.width, clip.height)
    g.font = hexFont()
    val metrics = g.fontMetrics
    val height = metrics.height
    val width = metrics.charWidth('0')
    val ascent = metrics.ascent
    val first = maxOf(0, clip.y / height)
    val last = minOf(layout.rows - 1, (clip.y + clip.height) / height)
    val digits = digits
    val foreground = UIUtil.getListForeground()
    for (r in first..last) {
      val y = r * height
      val baseline = y + ascent
      fun x(column: Int): Int = padding + column * width
      val (skip, start, count) = layout.row(r)
      if (skip >= 0) {
        val skipped = layout.skipped(skip)
        g.color = Palette.HexOffset
        g.drawString(hex(skipped.offset, digits), x(0), baseline)
        val dots = "... ${String.format("%,d", skipped.length)} bytes ..."
        if (skipped.offset in selectionStart until selectionEnd) {
          g.color = Palette.Selection
          g.fillRect(x(digits + 2), y, dots.length * width, height)
        }
        g.color = Palette.HexOffset
        g.drawString(dots, x(digits + 2), baseline)
        continue
      }
      val offset = layout.toOffset(start) // the bytes of a row follow each other in the data
      val n = source.read(offset, row, count)
      g.color = Palette.HexOffset
      g.drawString(hex(offset, digits), x(0), baseline)
      for (i in 0 until n) {
        val byteOffset = offset + i
        val selected = byteOffset in selectionStart until selectionEnd
        if (selected) {
          g.color = Palette.Selection
          // Between two selected bytes too
          val next = i + 1 < n && i != 15 && byteOffset + 1 < selectionEnd
          val cells = if (next) columnOfByte(i + 1) - columnOfByte(i) else 2
          g.fillRect(x(columnOfByte(i)), y, cells * width, height)
          g.fillRect(x(columnOfText() + i), y, width, height)
        }
        g.color = when (roles.roleAt(byteOffset)) {
          RoleMap.Type -> Palette.TypeByte
          RoleMap.Length -> Palette.LengthByte
          RoleMap.Outside -> Palette.HexOffset
          else -> foreground
        }
        val b = row[i].toInt() and 0xff
        g.drawString(HexDigits[b], x(columnOfByte(i)), baseline)
        g.color = Palette.HexText
        g.drawString(if (b in 32..126) b.toChar().toString() else ".", x(columnOfText() + i), baseline)
      }
    }
  }

  /** The offset in the data of the byte at a point (in hex or as text), or of a part that was not kept; -1 for none. */
  private fun offsetAt(x: Int, y: Int): Long {
    val height = lineHeight
    val r = y / height
    if (r < 0 || r >= layout.rows)
      return -1
    val column = (x - padding) / charWidth
    val (skip, start, count) = layout.row(r)
    if (skip >= 0)
      return if (column >= digits + 2) layout.skipped(skip).offset else -1
    for (i in 0 until count) {
      if (column == columnOfByte(i) || column == columnOfByte(i) + 1 || column == columnOfText() + i)
        return layout.toOffset(start) + i
    }
    return -1
  }

  override fun getToolTipText(event: MouseEvent): String? {
    val r = event.y / lineHeight
    if (r < 0 || r >= layout.rows)
      return null
    if (layout.row(r).skip >= 0)
      return "These bytes are not in memory: too large for practical debugging (or beyond the 256 MiB of a file that are kept)."
    val offset = offsetAt(event.x, event.y)
    return if (offset >= 0) "Offset $offset (0x${java.lang.Long.toHexString(offset).uppercase()})" else null
  }

  override fun getPreferredScrollableViewportSize(): Dimension = preferredSize

  override fun getScrollableUnitIncrement(visibleRect: Rectangle, orientation: Int, direction: Int): Int =
    if (orientation == SwingConstants.VERTICAL) lineHeight else charWidth

  override fun getScrollableBlockIncrement(visibleRect: Rectangle, orientation: Int, direction: Int): Int =
    if (orientation == SwingConstants.VERTICAL) maxOf(lineHeight, visibleRect.height - lineHeight) else visibleRect.width

  override fun getScrollableTracksViewportWidth(): Boolean = false
  override fun getScrollableTracksViewportHeight(): Boolean = false

  private companion object {
    val HexDigits = Array(256) { String.format("%02X", it) }

    fun hex(offset: Long, digits: Int): String = java.lang.Long.toHexString(offset).uppercase().padStart(digits, '0')
  }
}
