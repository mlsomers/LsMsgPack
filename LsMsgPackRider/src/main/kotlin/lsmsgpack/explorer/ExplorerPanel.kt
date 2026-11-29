package lsmsgpack.explorer

import com.intellij.icons.AllIcons
import com.intellij.ide.BrowserUtil
import com.intellij.openapi.Disposable
import com.intellij.openapi.actionSystem.ActionManager
import com.intellij.openapi.actionSystem.ActionUpdateThread
import com.intellij.openapi.actionSystem.AnActionEvent
import com.intellij.openapi.actionSystem.CommonShortcuts
import com.intellij.openapi.actionSystem.DefaultActionGroup
import com.intellij.openapi.actionSystem.IdeActions
import com.intellij.openapi.actionSystem.Separator
import com.intellij.openapi.application.ApplicationManager
import com.intellij.openapi.fileChooser.FileChooserFactory
import com.intellij.openapi.fileChooser.FileSaverDescriptor
import com.intellij.openapi.ide.CopyPasteManager
import com.intellij.openapi.options.ShowSettingsUtil
import com.intellij.openapi.project.DumbAwareAction
import com.intellij.openapi.project.DumbAwareToggleAction
import com.intellij.openapi.project.Project
import com.intellij.openapi.ui.ComboBox
import com.intellij.openapi.ui.Messages
import com.intellij.openapi.vfs.VirtualFile
import com.intellij.openapi.vfs.VirtualFileManager
import com.intellij.openapi.vfs.newvfs.BulkFileListener
import com.intellij.openapi.vfs.newvfs.events.VFileContentChangeEvent
import com.intellij.openapi.vfs.newvfs.events.VFileEvent
import com.intellij.ui.ColoredListCellRenderer
import com.intellij.ui.EditorNotificationPanel
import com.intellij.ui.OnePixelSplitter
import com.intellij.ui.ScrollPaneFactory
import com.intellij.ui.SearchTextField
import com.intellij.ui.SimpleTextAttributes
import com.intellij.ui.components.JBLabel
import com.intellij.ui.components.JBList
import com.intellij.ui.components.JBTextArea
import com.intellij.ui.components.panels.HorizontalLayout
import com.intellij.util.ui.JBUI
import com.intellij.util.ui.UIUtil
import java.awt.BorderLayout
import java.awt.Font
import java.awt.datatransfer.StringSelection
import java.awt.event.KeyAdapter
import java.awt.event.KeyEvent
import java.io.IOException
import java.nio.file.Files
import java.nio.file.Path
import java.nio.file.StandardCopyOption
import java.util.Base64
import java.util.concurrent.ExecutionException
import java.util.concurrent.atomic.AtomicInteger
import javax.swing.DefaultListModel
import javax.swing.JComponent
import javax.swing.JList
import javax.swing.JPanel
import javax.swing.ListSelectionModel

/**
 * The explorer of one payload (a file, or bytes from the clipboard or the debugger): MsgPack tree, issues, property grid, hex view and objects,
 * from the model of the inspector (LsMsgPack.Inspector, as the VS Code extension and the cross-platform explorer show it). The UI only shows it.
 */
/**
 * @param warning shown above the explorer (e.g. only the first bytes of a value were read from the debugger)
 * @param inToolWindow a tab of the tool window (its toolbar opens the data in an editor), else an editor (its toolbar shows it in the tool window)
 */
class ExplorerPanel(private val project: Project, private val file: VirtualFile, warning: String? = null, private val inToolWindow: Boolean = false) : JPanel(BorderLayout()), Disposable {
  private val doc = "rider-" + Documents.incrementAndGet()
  private val settings = ExplorerSettings.getInstance()

  // The data: a local file is read by the inspector and, for the hex view, by FileByteSource; other files (the clipboard's, the debugger's) are in memory
  private val path: Path? = if (file.isInLocalFileSystem) file.toNioPath() else null
  @Volatile private var bytes: ByteArray? = null
  private var source: ByteSource = ArrayByteSource(ByteArray(0))
  private var model = LoadResult()
  private var objectsMode = "auto" // auto for new data, show or hide when chosen for this data
  private var loads = 0 // the newest load: older answers are dropped
  @Volatile private var loadedClient: InspectorClient? = null // the process (and its generation) that has the document
  @Volatile private var loadedGeneration = 0
  private var disposed = false
  private var syncing = false // an item selected for the selected object: the object stays selected
  private var hexClicked = false // an item selected by a click in the hex view: the view stays where it is

  private val tree = ModelTree<ItemModel>({ it.id }, { it.parent })
  private val props = PropertyGrid()
  private val issues = JBList<IssueModel>()
  private val issueTitle = JBLabel()
  private val issueMessage = JBTextArea()
  private val hex = HexView()
  private val objectTree = ModelTree<ObjectModel>({ it.id }, { it.parent })
  private val objectProps = PropertyGrid()
  private val body = OnePixelSplitter(true, 0.66f)
  private val objectsPane: JComponent
  private val status = JBLabel()

  // The toolbar
  private val limitBox = ComboBox<String>()
  private val limits = ArrayList(listOf(500L, 1000L, 10000L, 100000L, 0L))
  private val endianBox = ComboBox(EndianTexts.toTypedArray())
  private val searchField = SearchTextField(false)
  private val searchCount = JBLabel()

  // The search (as the VS Code explorer): the first step asks the inspector, the next ones move through what it found
  private var searchText: String? = null
  private var searchMatchCase = false
  private var searchFound: List<Int> = emptyList()
  private var searchTotal = 0
  private var searchPosition = -1
  private var searchGeneration = 0

  init {
    tree.selected = ::onItemSelected
    props.linkClicked = { tree.select(it) }
    objectTree.selected = ::onObjectSelected
    objectProps.linkClicked = { tree.select(it) }
    hex.byteClicked = ::onByteClicked

    issues.selectionMode = ListSelectionModel.SINGLE_SELECTION
    issues.cellRenderer = object : ColoredListCellRenderer<IssueModel>() {
      override fun customizeCellRenderer(list: JList<out IssueModel>, value: IssueModel?, index: Int, selected: Boolean, hasFocus: Boolean) {
        if (value == null)
          return
        append(severitySymbol(value.severity) + " ")
        if (value.bytes > 0)
          append(value.bytes.toString() + "  ", SimpleTextAttributes.GRAYED_ATTRIBUTES)
        append(value.message.replace("\r\n", " ").replace('\n', ' ')) // one row per issue
        toolTipText = htmlTip(value.message) // all of it
      }
    }
    issues.addListSelectionListener {
      if (it.valueIsAdjusting)
        return@addListSelectionListener
      val issue = issues.selectedValue
      showIssueDetails(issue)
      if (issue != null && issue.item >= 0)
        tree.select(issue.item)
    }
    issueTitle.font = issueTitle.font.deriveFont(Font.BOLD)
    issueMessage.isEditable = false
    issueMessage.lineWrap = true
    issueMessage.wrapStyleWord = true
    issueMessage.isOpaque = false
    val issueDetails = JPanel(BorderLayout(0, JBUI.scale(2)))
    issueDetails.border = JBUI.Borders.empty(4, 6)
    issueDetails.add(issueTitle, BorderLayout.NORTH)
    issueDetails.add(issueMessage, BorderLayout.CENTER)

    // The issues with the whole message of the selected one beside them, below the tree; the properties above the hex view (as the other explorers)
    val issuesPane = split(false, 0.6f, ScrollPaneFactory.createScrollPane(issues, true), ScrollPaneFactory.createScrollPane(issueDetails, true))
    val left = split(true, 0.75f, ScrollPaneFactory.createScrollPane(tree.tree, true), captioned("Issues", issuesPane))
    val right = split(true, 0.5f, props.component, ScrollPaneFactory.createScrollPane(hex, true))
    val main = split(false, 0.5f, left, right)
    objectsPane = captioned("Objects", split(false, 0.5f, ScrollPaneFactory.createScrollPane(objectTree.tree, true), objectProps.component))
    body.firstComponent = main
    body.setHonorComponentsMinimumSize(false)

    status.border = JBUI.Borders.empty(2, 6)
    val top = JPanel(BorderLayout())
    top.add(createToolbar(), BorderLayout.NORTH)
    if (warning != null) {
      val banner = EditorNotificationPanel(EditorNotificationPanel.Status.Warning)
      banner.text = warning
      top.add(banner, BorderLayout.SOUTH)
    }
    add(top, BorderLayout.NORTH)
    add(body, BorderLayout.CENTER)
    add(status, BorderLayout.SOUTH)

    registerShortcuts()
    // The settings of the toolbar are shared: another explorer (or Settings | Tools) changed them
    ApplicationManager.getApplication().messageBus.connect(this).subscribe(ExplorerSettings.Changed, ExplorerSettings.Listener {
      updateToolbar()
      load(true)
    })
    // The file changed (on disk, or written by the IDE): read it again
    if (path != null) {
      project.messageBus.connect(this).subscribe(VirtualFileManager.VFS_CHANGES, object : BulkFileListener {
        override fun after(events: List<VFileEvent>) {
          if (events.any { it is VFileContentChangeEvent && it.file == file })
            load(true)
        }
      })
    }
    load(false)
  }

  /** What takes the focus when the editor is selected. */
  val preferredFocus: JComponent get() = tree.tree

  // For the tests (ExplorerPanelTest)
  internal val currentModel: LoadResult get() = model
  internal val statusText: String get() = status.text
  internal val selectedItem: Int get() = tree.selectedId
  internal val selectedObject: Int get() = objectTree.selectedId
  internal val searchCountText: String get() = searchCount.text
  internal val hexSelection: Pair<Long, Long> get() = hex.selection
  internal val objectsVisible: Boolean get() = objectsShown
  internal fun selectItem(id: Int) = tree.select(id)
  internal fun selectObject(id: Int) = objectTree.select(id)
  internal fun clickByte(offset: Long) = onByteClicked(offset)
  internal fun searchFor(text: String, forward: Boolean) {
    searchField.text = text
    searchStep(forward)
  }
  internal fun showObjectsFor(show: Boolean) {
    objectsMode = if (show) "show" else "hide"
    load(true)
  }

  // ---------------------------------------------------------------- Loading

  /**
   * Reads the data with the settings in the background (a large payload takes a while), then shows it.
   * @param keepSelection the same data with other settings: select the item at the same offset again, and keep showing or hiding the objects
   */
  fun load(keepSelection: Boolean) {
    if (disposed)
      return
    val load = ++loads
    val before = if (keepSelection) model.items.getOrNull(tree.selectedId) else null
    if (!keepSelection)
      objectsMode = "auto" // new data: the objects are shown when it was likely written from objects
    val loadSettings = settings.loadSettings(objectsMode)
    status.foreground = UIUtil.getLabelForeground()
    status.text = "Reading ${file.presentableName}..."
    ApplicationManager.getApplication().executeOnPooledThread {
      try {
        val result = request(loadSettings, true)
        // A file is read again (it may have changed), bytes in memory stay the same
        val current = source
        val next: ByteSource = if (path != null) FileByteSource(path) else if (current is ArrayByteSource && current.bytes === bytes) current else ArrayByteSource(bytes!!)
        ApplicationManager.getApplication().invokeLater {
          if (disposed || load != loads) {
            if (next !== source)
              next.close()
            return@invokeLater
          }
          show(result, next, before)
        }
      } catch (e: Exception) {
        ApplicationManager.getApplication().invokeLater {
          if (!disposed && load == loads)
            showFailure(e)
        }
      }
    }
  }

  /**
   * The load request (on a background thread): a file by its path, bytes only when the inspector does not have them (a new process, or never sent).
   * "Unknown document" (the process was started again meanwhile) sends them once more.
   */
  private fun request(loadSettings: LoadSettings, retry: Boolean): LoadResult {
    val client = InspectorService.getInstance().client()
    try {
      val result = if (path != null) {
        client.loadFile(doc, path.toString(), loadSettings).get()
      } else {
        val data = bytes ?: file.contentsToByteArray().also { bytes = it }
        val known = loadedClient === client && loadedGeneration != 0 && loadedGeneration == client.generation
        client.load(doc, if (known) null else data, loadSettings).get()
      }
      loadedClient = client
      loadedGeneration = client.generation
      return result
    } catch (e: ExecutionException) {
      val cause = e.cause ?: e
      if (retry && cause is InspectorException && cause.message?.startsWith("Unknown document") == true) {
        loadedClient = null
        return request(loadSettings, false)
      }
      throw cause
    }
  }

  private fun show(result: LoadResult, next: ByteSource, before: ItemModel?) {
    if (next !== source)
      source.close()
    source = next
    model = result
    val kept = result.length - result.skipped.sumOf { it.length }
    hex.setData(source, HexLayout(kept.coerceIn(0, Int.MAX_VALUE.toLong()).toInt(), result.skipped), result.length, RoleMap(result.items))
    tree.setNodes(result.items, if (result.truncated) "Limit of ${result.displayLimit} displayed items reached (see Limit in the toolbar)..." else null)
    val issueModel = DefaultListModel<IssueModel>()
    issueModel.addAll(result.issues)
    issues.model = issueModel
    showIssueDetails(null)
    showObjects(result.objects)
    props.show(null)
    resetSearch()
    status.foreground = UIUtil.getLabelForeground()
    status.text = summary()
    if (result.error != null) {
      status.foreground = Palette.Error
      status.text = "The data could not be read: ${result.error} (Keep Processing after Errors in the settings menu shows what can be read)   ${file.presentableName}"
    }
    val select = if (before != null) findItem(before) else -1
    if (select >= 0)
      tree.select(select)
    else if (result.items.isNotEmpty())
      tree.select(0)
  }

  private fun showFailure(e: Throwable) {
    model = LoadResult()
    tree.setNodes(emptyList(), null)
    issues.model = DefaultListModel()
    showObjects(null)
    props.showMessage(null)
    hex.setData(ArrayByteSource(ByteArray(0)), HexLayout(0, emptyList()), 0, RoleMap(emptyList()))
    status.foreground = Palette.Error
    status.text = e.message ?: e.toString()
    status.toolTipText = htmlTip(e.message)
  }

  private fun summary(): String = "${model.length} bytes, ${model.items.size} items   ${file.presentableUrl}"

  /** The item read again from the same bytes: the same offset and kind, or else the first one at the offset (other settings can read other values there). */
  private fun findItem(before: ItemModel): Int {
    var sameOffset = -1
    for (item in model.items) {
      if (item.offset != before.offset)
        continue
      if (item.kind == before.kind && item.role == before.role)
        return item.id
      if (sameOffset < 0)
        sameOffset = item.id
    }
    return sameOffset
  }

  // ---------------------------------------------------------------- Selection

  /** @param id -1: the row of the limit */
  private fun onItemSelected(id: Int) {
    val item = model.items.getOrNull(id)
    if (item == null) {
      props.showMessage("More items are not shown, choose a higher limit.")
      hex.setSelection(-1, -1, false)
      return
    }
    props.show(item.props)
    hex.setSelection(item.offset, item.offset + item.length, !hexClicked)
    status.foreground = UIUtil.getLabelForeground()
    status.text = "Offset: ${item.offset} (0x${java.lang.Long.toHexString(item.offset).uppercase()})   ${summary()}"
    if (!syncing)
      selectObjectFor(id)
  }

  /** A click on a byte (in hex or as text) or on a part that is not in memory selects the item it belongs to, without scrolling the hex view. */
  private fun onByteClicked(offset: Long) {
    val id = itemAt(offset)
    if (id < 0)
      return
    hexClicked = true
    try {
      tree.select(id)
    } finally {
      hexClicked = false
    }
  }

  /** The item a byte belongs to: the last item in the order of the tree that holds it (the innermost), the root for a byte of none. */
  private fun itemAt(offset: Long): Int {
    val items = model.items
    for (i in items.indices.reversed()) {
      val item = items[i]
      if (item.offset <= offset && (item.offset + item.length > offset || i == 0))
        return i
    }
    return -1
  }

  private fun showIssueDetails(issue: IssueModel?) {
    if (issue == null) {
      val count = model.issues.size
      issueTitle.text = ""
      issueMessage.text = if (count == 0) "" else "$count ${if (count == 1) "issue" else "issues"}: select one to read all of it."
      return
    }
    val saved = if (issue.bytes > 0) "   ${issue.bytes} ${if (issue.bytes == 1) "byte" else "bytes"} another encoding would have saved" else ""
    issueTitle.text = "${severitySymbol(issue.severity)} ${severityName(issue.severity)}$saved"
    issueMessage.text = issue.message
    issueMessage.caretPosition = 0
  }

  // ---------------------------------------------------------------- Objects

  private val objectsShown: Boolean get() = body.secondComponent != null

  private fun showObjects(objects: ObjectsModel?) {
    if (objects == null) {
      objectTree.setNodes(emptyList(), null)
      objectProps.show(null)
      body.secondComponent = null
      return
    }
    objectTree.setNodes(objects.nodes, if (objects.truncated) "More objects are not shown (see Limit in the toolbar)..." else null)
    objectProps.show(null)
    body.secondComponent = objectsPane
  }

  /** The object of an item: walking up its parents, else the root. */
  private fun selectObjectFor(itemId: Int) {
    val objects = model.objects ?: return
    var id = itemId
    var node = -1
    while (id >= 0 && node < 0) {
      node = objects.itemObjects.getOrElse(id) { -1 }
      if (node < 0)
        id = model.items.getOrNull(id)?.parent ?: -1
    }
    if (node < 0)
      node = 0
    syncing = true
    try {
      objectTree.select(node)
    } finally {
      syncing = false
    }
  }

  /** Selects the object's first item (the object stays selected) and all of its bytes. */
  private fun onObjectSelected(id: Int) {
    val node = model.objects?.nodes?.getOrNull(id)
    if (node == null) {
      objectProps.showMessage(if (id < 0) "More objects are not shown, choose a higher limit." else null)
      return
    }
    objectProps.show(node.props)
    if (syncing)
      return
    syncing = true
    try {
      if (node.item >= 0)
        tree.select(node.item)
      if (node.start >= 0)
        hex.setSelection(node.start, node.end, true)
    } finally {
      syncing = false
    }
  }

  // ---------------------------------------------------------------- Search

  private fun resetSearch() {
    searchGeneration++
    searchText = null
    searchFound = emptyList()
    searchTotal = 0
    searchPosition = -1
    searchCount.text = ""
  }

  /** The next (or previous) match; the first step asks the inspector, a new load or other text starts again. */
  private fun searchStep(forward: Boolean) {
    val text = searchField.text
    if (text.isEmpty()) {
      resetSearch()
      return
    }
    val matchCase = settings.state.matchCase
    if (text == searchText && matchCase == searchMatchCase) {
      if (searchFound.isEmpty())
        return
      searchPosition = (searchPosition + (if (forward) 1 else -1) + searchFound.size) % searchFound.size
      showSearchPosition()
      return
    }
    resetSearch()
    val generation = searchGeneration
    searchCount.text = "…"
    val loadSettings = settings.loadSettings(objectsMode)
    ApplicationManager.getApplication().executeOnPooledThread {
      try {
        val client = InspectorService.getInstance().client()
        if (loadedClient !== client || loadedGeneration != client.generation)
          request(loadSettings, true) // the process was started again: the inspector needs the document first
        val found = client.search(doc, text, matchCase).get()
        ApplicationManager.getApplication().invokeLater {
          if (disposed || generation != searchGeneration)
            return@invokeLater
          searchText = text
          searchMatchCase = matchCase
          searchFound = found.displayed
          searchTotal = found.total
          searchPosition = if (searchFound.isEmpty()) -1 else if (forward) 0 else searchFound.size - 1
          showSearchPosition()
        }
      } catch (e: Exception) {
        ApplicationManager.getApplication().invokeLater {
          if (!disposed && generation == searchGeneration) {
            searchCount.text = "!"
            searchCount.toolTipText = htmlTip((if (e is ExecutionException) e.cause else e)?.message)
          }
        }
      }
    }
  }

  /** The count is position/found, plus /total when items beyond the display limit match. */
  private fun showSearchPosition() {
    val total = if (searchTotal > searchFound.size) "/$searchTotal" else ""
    searchCount.text = "${searchPosition + 1}/${searchFound.size}$total"
    searchCount.toolTipText = if (total.isEmpty()) null else "$searchTotal items match, ${searchTotal - searchFound.size} of them beyond the display limit."
    if (searchPosition >= 0)
      tree.select(searchFound[searchPosition])
  }

  // ---------------------------------------------------------------- Toolbar

  private fun createToolbar(): JComponent {
    val file = DefaultActionGroup()
    file.add(action("Open File...", "Opens a file in the MsgPack Explorer", AllIcons.Actions.MenuOpen) { Explorer.chooseFile(project) })
    file.add(action("Explore Bytes from Clipboard", "Shows the bytes on the clipboard (hex, base64, delimited values, a copied file)", AllIcons.Actions.MenuPaste) { Explorer.fromClipboard(project) })
    file.add(action("Save As...", "Saves the data to a file", AllIcons.Actions.MenuSaveall) { saveAs() })
    val copy = DefaultActionGroup("Copy", true)
    copy.templatePresentation.icon = AllIcons.Actions.Copy
    copy.add(action("Copy as Hex", "Copies all the bytes as hex (pairs separated by spaces)", null) { copyData(false) })
    copy.add(action("Copy as Base64", "Copies all the bytes as base64", null) { copyData(true) })
    file.add(copy)
    file.add(action("Read Again", "Reads the data again", AllIcons.Actions.Refresh) { load(true) })
    if (inToolWindow)
      file.add(action("Open in Editor", "Opens the data in an editor tab", AllIcons.Actions.MoveToWindow) { Explorer.open(project, this.file) })
    else
      file.add(action("Show in Tool Window", "Shows the data in the MsgPack Explorer tool window (it docks at a side or the bottom)", AllIcons.Actions.MoveToBottomLeft) {
        ExplorerToolWindow.show(project, this.file.presentableName, this.file)
      })
    file.add(Separator.getInstance())
    file.add(object : DumbAwareToggleAction("Objects", "Shows or hides the objects of this data", AllIcons.Nodes.Class) {
      override fun isSelected(e: AnActionEvent): Boolean = objectsShown
      override fun setSelected(e: AnActionEvent, state: Boolean) {
        objectsMode = if (state) "show" else "hide"
        load(true)
      }
      override fun getActionUpdateThread(): ActionUpdateThread = ActionUpdateThread.EDT
    })
    val options = DefaultActionGroup("Settings", true)
    options.templatePresentation.icon = AllIcons.General.GearPlain
    options.add(settingToggle("Keep Processing after Errors",
      "A \"best effort\" view of the contents after an error. The items after an error are not reliable (shown in gray italics).",
      { it.continueOnError }, { o, v -> o.continueOnError = v }))
    options.add(settingToggle("LsMsgPack Extensions",
      "Read extension type 1 as a decimal, 5 as a reference, 6 as a DateTime and the streams LsMsgPack writes. Off: plain MsgPack, for data of other writers that use these extension types for something else.",
      { it.lsMsgPackExtensions }, { o, v -> o.lsMsgPackExtensions = v }))
    options.add(settingToggle("Match Case", "The search tells upper and lower case apart", { it.matchCase }, { o, v -> o.matchCase = v }, reload = false))
    options.add(Separator.getInstance())
    options.add(action("Settings...", "The .NET runtime and when the objects are shown", null) {
      ShowSettingsUtil.getInstance().showSettingsDialog(project, ExplorerConfigurable::class.java)
    })
    options.add(action("Documentation", "The explorer's documentation on GitHub", AllIcons.Actions.Help) { BrowserUtil.browse(DocumentationUrl) })
    file.add(options)

    val toolbar = ActionManager.getInstance().createActionToolbar("LsMsgPack.Explorer", file, true)
    toolbar.targetComponent = this

    // A limit of an older version or edited by hand is kept as a choice
    if (!limits.contains(settings.state.displayLimit))
      limits.add(limits.size - 1, settings.state.displayLimit)
    for (limit in limits)
      limitBox.addItem(if (limit <= 0) "All (no limit)" else limit.toString())
    limitBox.toolTipText = LimitTip
    endianBox.toolTipText = EndianTip
    updateToolbar()
    limitBox.addActionListener {
      val index = limitBox.selectedIndex
      if (index < 0 || limits[index] == settings.state.displayLimit)
        return@addActionListener
      settings.state.displayLimit = limits[index]
      settings.changed()
    }
    endianBox.addActionListener {
      val index = endianBox.selectedIndex
      if (index < 0 || EndianValues[index] == (settings.state.endian ?: ExplorerSettings.DefaultEndian))
        return@addActionListener
      settings.state.endian = EndianValues[index]
      settings.changed()
    }

    searchField.textEditor.toolTipText = "Search the items' text (Enter: next, Shift+Enter: previous, Escape: clear)"
    searchField.textEditor.addKeyListener(object : KeyAdapter() {
      override fun keyPressed(e: KeyEvent) {
        when (e.keyCode) {
          KeyEvent.VK_ENTER -> {
            searchStep(!e.isShiftDown)
            e.consume()
          }
          KeyEvent.VK_ESCAPE -> {
            searchField.text = ""
            resetSearch()
            e.consume()
          }
        }
      }
    })
    val searchActions = DefaultActionGroup()
    searchActions.add(action("Previous Match", "Shift+Enter, Shift+F3", AllIcons.Actions.PreviousOccurence) { searchStep(false) })
    searchActions.add(action("Next Match", "Enter, F3", AllIcons.Actions.NextOccurence) { searchStep(true) })
    val searchToolbar = ActionManager.getInstance().createActionToolbar("LsMsgPack.Explorer.Search", searchActions, true)
    searchToolbar.targetComponent = this

    val panel = JPanel(HorizontalLayout(JBUI.scale(6)))
    panel.border = JBUI.Borders.customLineBottom(com.intellij.ui.JBColor.border())
    panel.add(toolbar.component)
    panel.add(label("Limit:", LimitTip))
    panel.add(limitBox)
    panel.add(label("Endianness:", EndianTip))
    panel.add(endianBox)
    panel.add(searchField)
    panel.add(searchToolbar.component)
    panel.add(searchCount)
    return panel
  }

  /** The toolbar's choices as the settings are. */
  private fun updateToolbar() {
    val limit = settings.state.displayLimit
    if (!limits.contains(limit)) {
      limits.add(limits.size - 1, limit)
      limitBox.insertItemAt(limit.toString(), limits.size - 2)
    }
    limitBox.selectedIndex = limits.indexOf(limit)
    endianBox.selectedIndex = EndianValues.indexOf(settings.state.endian ?: ExplorerSettings.DefaultEndian).coerceAtLeast(0)
  }

  private fun registerShortcuts() {
    action("Find", null, null) {
      searchField.requestFocusInWindow()
      searchField.selectText()
    }.registerCustomShortcutSet(CommonShortcuts.getFind(), this, this)
    action("Next Match", null, null) { searchStep(true) }
      .registerCustomShortcutSet(ActionManager.getInstance().getAction(IdeActions.ACTION_FIND_NEXT).shortcutSet, this, this)
    action("Previous Match", null, null) { searchStep(false) }
      .registerCustomShortcutSet(ActionManager.getInstance().getAction(IdeActions.ACTION_FIND_PREVIOUS).shortcutSet, this, this)
  }

  private fun settingToggle(text: String, description: String, get: (ExplorerSettings.Options) -> Boolean, set: (ExplorerSettings.Options, Boolean) -> Unit, reload: Boolean = true) =
    object : DumbAwareToggleAction(text, description, null) {
      override fun isSelected(e: AnActionEvent): Boolean = get(settings.state)
      override fun setSelected(e: AnActionEvent, state: Boolean) {
        set(settings.state, state)
        if (reload)
          settings.changed()
        else
          resetSearch()
      }
      override fun getActionUpdateThread(): ActionUpdateThread = ActionUpdateThread.EDT
    }

  // ---------------------------------------------------------------- Save, copy

  private fun saveAs() {
    val descriptor = FileSaverDescriptor("Save MsgPack Data", "Saves the bytes to a file", "msgpack")
    val target = FileChooserFactory.getInstance().createSaveFileDialog(descriptor, project).save(file.nameWithoutExtension + ".msgpack") ?: return
    val to = target.file.toPath()
    ApplicationManager.getApplication().executeOnPooledThread {
      try {
        if (path != null)
          Files.copy(path, to, StandardCopyOption.REPLACE_EXISTING)
        else
          Files.write(to, bytes ?: file.contentsToByteArray())
        ApplicationManager.getApplication().invokeLater { status.text = "Saved to $to" }
      } catch (e: IOException) {
        ApplicationManager.getApplication().invokeLater { Messages.showErrorDialog(project, e.message, "Save MsgPack Data") }
      }
    }
  }

  /** All the bytes as hex or base64 on the clipboard, up to 64 MiB. */
  private fun copyData(base64: Boolean) {
    if (model.length > MaxCopyBytes) {
      Messages.showInfoMessage(project, "The data is larger than 64 MiB: save it to a file instead.", "Copy MsgPack Data")
      return
    }
    ApplicationManager.getApplication().executeOnPooledThread {
      try {
        val data = if (path != null) Files.readAllBytes(path) else bytes ?: file.contentsToByteArray()
        val text = if (base64) Base64.getEncoder().encodeToString(data) else Explorer.toHex(data)
        ApplicationManager.getApplication().invokeLater {
          CopyPasteManager.getInstance().setContents(StringSelection(text))
          status.text = "Copied ${data.size} bytes as ${if (base64) "base64" else "hex"}"
        }
      } catch (e: IOException) {
        ApplicationManager.getApplication().invokeLater { Messages.showErrorDialog(project, e.message, "Copy MsgPack Data") }
      }
    }
  }

  override fun dispose() {
    disposed = true
    source.close()
    val client = loadedClient
    if (client != null)
      ApplicationManager.getApplication().executeOnPooledThread { client.close(doc) }
  }

  private companion object {
    val Documents = AtomicInteger()
    val EndianValues = listOf("SwapIfCurrentSystemIsLittleEndian", "NeverSwap", "AlwaysSwap")
    val EndianTexts = listOf("Reorder if system is little endian (default)", "Never reorder", "Always reorder")
    const val LimitTip = "More items take longer to process and it may seem like the IDE freezes for a while"
    const val EndianTip = "Override specification (for debugging purposes). MsgPack is big-endian: on little-endian systems the bytes of numbers are reordered."
    const val DocumentationUrl = "https://github.com/mlsomers/LsMsgPack/blob/master/LsMsgPackRider/README.md"
    const val MaxCopyBytes = 64L * 1024 * 1024

    fun split(vertical: Boolean, proportion: Float, first: JComponent, second: JComponent): OnePixelSplitter {
      val splitter = OnePixelSplitter(vertical, proportion)
      splitter.firstComponent = first
      splitter.secondComponent = second
      splitter.setHonorComponentsMinimumSize(false)
      return splitter
    }

    /** A pane with a small caption above it (to tell the objects from the MsgPack items). */
    fun captioned(caption: String, content: JComponent): JComponent {
      val panel = JPanel(BorderLayout())
      val label = JBLabel(caption.uppercase())
      label.font = JBUI.Fonts.smallFont()
      label.foreground = Palette.Caption
      label.border = JBUI.Borders.empty(2, 6)
      panel.add(label, BorderLayout.NORTH)
      panel.add(content, BorderLayout.CENTER)
      return panel
    }

    fun label(text: String, tip: String): JBLabel = JBLabel(text).apply { toolTipText = tip }

    fun action(text: String, description: String?, icon: javax.swing.Icon?, run: () -> Unit): DumbAwareAction =
      object : DumbAwareAction(text, description, icon) {
        override fun actionPerformed(e: AnActionEvent) = run()
      }

    /** The symbol of an issue's severity (LsMsgPackDebug's ValidationSeverity), as the other explorers show them. */
    fun severitySymbol(severity: String): String = when (severity) {
      "Error" -> "✖"
      "Warning" -> "⚠"
      "Comment" -> "ℹ"
      "ReadAbortError" -> "⛔"
      "SecurityVulnerability" -> "🛡"
      else -> "•"
    }

    fun severityName(severity: String): String = when (severity) {
      "ReadAbortError" -> "Reading stopped here"
      "SecurityVulnerability" -> "Security vulnerability"
      else -> severity
    }
  }
}
