package lsmsgpack.explorer

import com.intellij.ui.ColoredTreeCellRenderer
import com.intellij.ui.ScrollPaneFactory
import com.intellij.ui.SimpleTextAttributes
import com.intellij.ui.treeStructure.Tree
import com.intellij.util.ui.JBUI
import com.intellij.util.ui.tree.TreeUtil
import java.awt.Dimension
import java.awt.Font
import java.awt.LayoutManager
import java.awt.Rectangle
import javax.swing.JComponent
import javax.swing.JPanel
import javax.swing.JScrollPane
import javax.swing.JTree
import javax.swing.ScrollPaneConstants
import javax.swing.Scrollable
import javax.swing.SwingConstants
import javax.swing.ToolTipManager
import javax.swing.tree.DefaultMutableTreeNode
import javax.swing.tree.DefaultTreeModel
import javax.swing.tree.TreePath
import javax.swing.tree.TreeSelectionModel

/**
 * Rows more compact than the IDE's (its trees, tables and lists have rows of 20-24 pixels): the UI font's height and 2 pixels, at least the badges' height and 2.
 * Set again when the font changes (another theme, zoom).
 */
fun compactRows(component: JComponent, apply: (Int) -> Unit) {
  fun update() = apply(maxOf(component.getFontMetrics(component.font).height + JBUI.scale(2), JBUI.scale(16)))
  update()
  component.addPropertyChangeListener("font") { update() }
}

/** A panel of text that wraps at the width of its scroll pane (a JPanel in a JScrollPane keeps the widest size it ever had: a horizontal scrollbar that stays). */
class WrappingPanel(layout: LayoutManager) : JPanel(layout), Scrollable {
  override fun getPreferredScrollableViewportSize(): Dimension = preferredSize
  override fun getScrollableUnitIncrement(visibleRect: Rectangle, orientation: Int, direction: Int): Int = JBUI.scale(16)
  override fun getScrollableBlockIncrement(visibleRect: Rectangle, orientation: Int, direction: Int): Int =
    if (orientation == SwingConstants.VERTICAL) visibleRect.height else visibleRect.width
  override fun getScrollableTracksViewportWidth(): Boolean = true
  override fun getScrollableTracksViewportHeight(): Boolean = false
}

/** A scroll pane without a horizontal scrollbar (the text in it wraps). */
fun verticalScrollPane(content: JComponent): JScrollPane {
  val pane = ScrollPaneFactory.createScrollPane(content, true)
  pane.horizontalScrollBarPolicy = ScrollPaneConstants.HORIZONTAL_SCROLLBAR_NEVER
  return pane
}

/** The row at the end of a tree when the display limit was reached. */
class LimitRow(val text: String)

/**
 * A tree of items or objects (the nodes come as a list with parent ids, depth first), with the badges of the other explorers.
 * [selected] gets the id of the selected node, -1 for the limit row.
 */
class ModelTree<T : Any>(private val id: (T) -> Int, private val parent: (T) -> Int) {
  private var nodes: Array<DefaultMutableTreeNode?> = emptyArray()
  private var silent = false

  val tree = Tree(DefaultTreeModel(DefaultMutableTreeNode()))

  var selected: (Int) -> Unit = {}

  init {
    tree.isRootVisible = false
    tree.showsRootHandles = true
    tree.selectionModel.selectionMode = TreeSelectionModel.SINGLE_TREE_SELECTION
    tree.cellRenderer = Renderer()
    // Rows of one height: JTree then lays out large trees without measuring every row
    tree.isLargeModel = true
    compactRows(tree) { tree.rowHeight = it }
    ToolTipManager.sharedInstance().registerComponent(tree)
    tree.addTreeSelectionListener {
      if (silent)
        return@addTreeSelectionListener
      val node = tree.lastSelectedPathComponent as? DefaultMutableTreeNode ?: return@addTreeSelectionListener
      @Suppress("UNCHECKED_CAST")
      when (val value = node.userObject) {
        is LimitRow -> selected(-1)
        null -> {}
        else -> selected(id(value as T))
      }
    }
  }

  /** The id of the selected node, -1 for none or the limit row. */
  val selectedId: Int
    get() {
      val node = tree.lastSelectedPathComponent as? DefaultMutableTreeNode ?: return -1
      @Suppress("UNCHECKED_CAST")
      val value = node.userObject as? T ?: return -1
      return if (value is LimitRow) -1 else id(value)
    }

  /** Shows other nodes, all expanded as the explorers do (the first levels only for very large trees). */
  fun setNodes(list: List<T>, limit: String?) {
    val root = DefaultMutableTreeNode()
    val created = arrayOfNulls<DefaultMutableTreeNode>(list.size)
    for (i in list.indices) {
      val value = list[i]
      val node = DefaultMutableTreeNode(value)
      created[i] = node
      val p = parent(value)
      (if (p in 0 until i) created[p] ?: root else root).add(node)
    }
    if (limit != null)
      root.add(DefaultMutableTreeNode(LimitRow(limit), false))
    nodes = created
    silent = true
    try {
      (tree.model as DefaultTreeModel).setRoot(root)
      if (list.size <= ExpandAllLimit)
        TreeUtil.expandAll(tree)
      else
        TreeUtil.expand(tree, 2)
    } finally {
      silent = false
    }
  }

  /** Selects a node (its parents are expanded) and scrolls to it; [report] false: without calling [selected]. */
  fun select(nodeId: Int, report: Boolean = true) {
    val node = if (nodeId in nodes.indices) nodes[nodeId] else null
    if (node == null) {
      if (nodeId == -1) {
        silent = !report
        try {
          tree.clearSelection()
        } finally {
          silent = false
        }
      }
      return
    }
    val path = TreePath(node.path)
    silent = !report
    try {
      tree.selectionPath = path
    } finally {
      silent = false
    }
    tree.scrollPathToVisible(path)
  }

  private inner class Renderer : ColoredTreeCellRenderer() {
    override fun customizeCellRenderer(tree: JTree, value: Any?, selected: Boolean, expanded: Boolean, leaf: Boolean, row: Int, hasFocus: Boolean) {
      when (val item = (value as? DefaultMutableTreeNode)?.userObject) {
        is ItemModel -> {
          icon = BadgeIcon.of(item.kind, item.truncated)
          if (item.role == "key" || item.role == "value")
            append(item.role + " ", SimpleTextAttributes.GRAYED_SMALL_ATTRIBUTES)
          val attributes = when {
            item.kind == "error" -> SimpleTextAttributes(SimpleTextAttributes.STYLE_PLAIN, Palette.Error)
            item.guess -> SimpleTextAttributes.GRAYED_ITALIC_ATTRIBUTES
            item.schema -> SimpleTextAttributes(SimpleTextAttributes.STYLE_PLAIN, Palette.Schema)
            else -> SimpleTextAttributes.REGULAR_ATTRIBUTES
          }
          append(item.text, attributes)
          toolTipText = htmlTip(itemTip(item))
        }
        is ObjectModel -> {
          icon = BadgeIcon.of(item.kind)
          val attributes = when {
            item.error != null -> SimpleTextAttributes(SimpleTextAttributes.STYLE_PLAIN, Palette.Error)
            item.guess -> SimpleTextAttributes(Font.ITALIC, null)
            else -> SimpleTextAttributes.REGULAR_ATTRIBUTES
          }
          append(item.text, attributes)
          toolTipText = htmlTip(item.error ?: if (item.guess) "${item.text}\nThe type is inferred from the shape of the data (no type id)." else null)
        }
        is LimitRow -> {
          icon = BadgeIcon.of("limit")
          append(item.text, SimpleTextAttributes.GRAYED_ATTRIBUTES)
          toolTipText = null
        }
        else -> {}
      }
    }
  }

  companion object {
    /** Larger trees are expanded two levels deep (expanding takes long for hundreds of thousands of rows) */
    const val ExpandAllLimit = 20000

    fun itemTip(item: ItemModel): String {
      val tip = StringBuilder(item.text)
      tip.append("\nOffset ").append(item.offset).append(" (0x").append(java.lang.Long.toHexString(item.offset).uppercase()).append("), ").append(item.length).append(" bytes")
      if (item.truncated)
        tip.append("\nToo large for practical debugging: only its first and last bytes or characters are kept.")
      if (item.guess)
        tip.append("\nAfter an error: may not be read correctly.")
      if (item.schema)
        tip.append("\nPart of the indexed schema.")
      return tip.toString()
    }
  }
}
