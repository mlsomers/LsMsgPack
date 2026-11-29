package lsmsgpack.explorer

import com.intellij.openapi.ui.Splitter
import com.intellij.ui.ColoredTableCellRenderer
import com.intellij.ui.OnePixelSplitter
import com.intellij.ui.ScrollPaneFactory
import com.intellij.ui.SimpleTextAttributes
import com.intellij.ui.components.JBLabel
import com.intellij.ui.components.JBTextArea
import com.intellij.ui.table.JBTable
import com.intellij.util.ui.JBUI
import com.intellij.util.ui.UIUtil
import java.awt.BorderLayout
import java.awt.Cursor
import java.awt.event.ActionEvent
import java.awt.event.KeyEvent
import java.awt.event.MouseAdapter
import java.awt.event.MouseEvent
import java.util.TreeMap
import javax.swing.AbstractAction
import javax.swing.JComponent
import javax.swing.JPanel
import javax.swing.JTable
import javax.swing.KeyStroke
import javax.swing.ListSelectionModel
import javax.swing.table.AbstractTableModel

/**
 * Read-only properties grouped by category, the categories sorted, with the name and description of the selected one below (as a categorized PropertyGrid and the other explorers).
 * A value with [PropModel.link] (a reference) is a link: a click or Enter calls [linkClicked].
 */
class PropertyGrid {
  private sealed class Row {
    class Category(val name: String) : Row()
    class Property(val prop: PropModel) : Row()
  }

  private var rows: List<Row> = emptyList()
  private var selectedName: String? = null // the property selected for the next item or object too, as a PropertyGrid does

  private val model = object : AbstractTableModel() {
    override fun getRowCount(): Int = rows.size
    override fun getColumnCount(): Int = 2
    override fun getColumnName(column: Int): String = if (column == 0) "Property" else "Value"
    override fun getValueAt(rowIndex: Int, columnIndex: Int): Any = rows[rowIndex]
    override fun isCellEditable(rowIndex: Int, columnIndex: Int): Boolean = false
  }

  private val table = JBTable(model)
  private val name = JBLabel().apply { font = font.deriveFont(java.awt.Font.BOLD) }
  private val description = JBTextArea().apply {
    isEditable = false
    lineWrap = true
    wrapStyleWord = true
    isOpaque = false
    border = JBUI.Borders.empty()
  }

  /** The id of the item a link goes to ([PropModel.link]). */
  var linkClicked: (Int) -> Unit = {}

  val component: JComponent

  init {
    table.selectionModel.selectionMode = ListSelectionModel.SINGLE_SELECTION
    table.setShowGrid(false)
    table.tableHeader.reorderingAllowed = false
    table.setDefaultRenderer(Any::class.java, Renderer())
    compactRows(table) { table.rowHeight = it }
    table.columnModel.getColumn(0).preferredWidth = JBUI.scale(160)
    table.columnModel.getColumn(1).preferredWidth = JBUI.scale(320)
    table.selectionModel.addListSelectionListener {
      if (it.valueIsAdjusting)
        return@addListSelectionListener
      val row = selectedRow()
      if (row is Row.Property) {
        selectedName = row.prop.name
        showDescription(row.prop)
      } else if (row is Row.Category) {
        showDescription(null)
      }
    }
    // A click on the value of a link follows it, as Enter does
    table.addMouseListener(object : MouseAdapter() {
      override fun mouseClicked(e: MouseEvent) {
        val link = linkAt(e)
        if (link != null && e.button == MouseEvent.BUTTON1)
          linkClicked(link)
      }
    })
    table.addMouseMotionListener(object : MouseAdapter() {
      override fun mouseMoved(e: MouseEvent) {
        table.cursor = if (linkAt(e) != null) Cursor.getPredefinedCursor(Cursor.HAND_CURSOR) else Cursor.getDefaultCursor()
      }
    })
    table.getInputMap(JComponent.WHEN_FOCUSED).put(KeyStroke.getKeyStroke(KeyEvent.VK_ENTER, 0), "followLink")
    table.actionMap.put("followLink", object : AbstractAction() {
      override fun actionPerformed(e: ActionEvent?) {
        val link = (selectedRow() as? Row.Property)?.prop?.link
        if (link != null)
          linkClicked(link)
      }
    })

    val details = WrappingPanel(BorderLayout(0, JBUI.scale(2)))
    details.border = JBUI.Borders.empty(4, 6)
    details.background = UIUtil.getPanelBackground()
    details.add(name, BorderLayout.NORTH)
    details.add(description, BorderLayout.CENTER)
    val splitter = OnePixelSplitter(true, 0.8f)
    splitter.firstComponent = ScrollPaneFactory.createScrollPane(table, true)
    splitter.secondComponent = verticalScrollPane(details)
    splitter.setHonorComponentsMinimumSize(false)
    splitter.dividerPositionStrategy = Splitter.DividerPositionStrategy.KEEP_SECOND_SIZE
    component = splitter
  }

  /** The component that takes the focus. */
  val focusComponent: JComponent get() = table

  /** Shows other properties (null: none), the property of the same name stays selected. */
  fun show(source: List<PropModel>?) {
    if (source == null) {
      showMessage(null)
      return
    }
    val categories = TreeMap<String, MutableList<PropModel>>()
    for (prop in source)
      categories.getOrPut(prop.category ?: "Misc") { ArrayList() }.add(prop)
    val list = ArrayList<Row>(source.size + categories.size)
    var select = -1
    for ((category, props) in categories) {
      list.add(Row.Category(category))
      for (prop in props) {
        if (select < 0 && prop.name == selectedName)
          select = list.size
        list.add(Row.Property(prop))
      }
    }
    rows = list
    table.emptyText.text = ""
    model.fireTableDataChanged()
    if (select >= 0) {
      val keep = selectedName
      table.selectionModel.setSelectionInterval(select, select)
      selectedName = keep
      table.scrollRectToVisible(table.getCellRect(select, 0, true))
    } else {
      showDescription(null)
    }
  }

  /** No properties, a message in their place (null: nothing). */
  fun showMessage(message: String?) {
    rows = emptyList()
    model.fireTableDataChanged()
    table.emptyText.text = message ?: ""
    showDescription(null)
  }

  private fun showDescription(prop: PropModel?) {
    name.text = prop?.name ?: ""
    description.text = prop?.description ?: ""
    description.caretPosition = 0
  }

  private fun selectedRow(): Row? {
    val index = table.selectedRow
    return if (index in rows.indices) rows[index] else null
  }

  private fun linkAt(e: MouseEvent): Int? {
    val row = table.rowAtPoint(e.point)
    if (row !in rows.indices || table.columnAtPoint(e.point) != 1)
      return null
    return (rows[row] as? Row.Property)?.prop?.link
  }

  private inner class Renderer : ColoredTableCellRenderer() {
    override fun customizeCellRenderer(table: JTable, value: Any?, selected: Boolean, hasFocus: Boolean, row: Int, column: Int) {
      when (value) {
        is Row.Category -> {
          if (!selected)
            background = Palette.Header
          if (column == 0)
            append(value.name, SimpleTextAttributes.REGULAR_BOLD_ATTRIBUTES)
        }
        is Row.Property -> {
          val prop = value.prop
          if (column == 0) {
            append(prop.name)
            toolTipText = htmlTip(prop.description)
          } else {
            val text = prop.value ?: ""
            val firstLine = text.lineSequence().firstOrNull() ?: ""
            append(if (firstLine.length < text.length) "$firstLine …" else firstLine,
              if (prop.link != null) SimpleTextAttributes.LINK_PLAIN_ATTRIBUTES else SimpleTextAttributes.REGULAR_ATTRIBUTES)
            toolTipText = if (text.length > 60 || firstLine.length < text.length) htmlTip(text) else null
          }
        }
      }
    }
  }
}
