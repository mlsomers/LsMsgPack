package lsmsgpack.explorer

import com.intellij.openapi.actionSystem.ActionUpdateThread
import com.intellij.openapi.actionSystem.AnActionEvent
import com.intellij.openapi.actionSystem.CommonDataKeys
import com.intellij.openapi.application.ApplicationManager
import com.intellij.openapi.application.ModalityState
import com.intellij.openapi.diagnostic.logger
import com.intellij.openapi.extensions.ExtensionPointName
import com.intellij.openapi.progress.ProgressIndicator
import com.intellij.openapi.progress.Task
import com.intellij.openapi.project.DumbAwareAction
import com.intellij.openapi.project.Project
import com.intellij.openapi.ui.Messages
import com.intellij.openapi.ui.popup.JBPopupFactory
import com.intellij.ui.SimpleColoredText
import com.intellij.ui.SimpleTextAttributes
import com.intellij.ui.awt.RelativePoint
import com.intellij.xdebugger.XDebugSession
import com.intellij.xdebugger.XDebuggerManager
import com.intellij.xdebugger.evaluation.XDebuggerEvaluator
import com.intellij.xdebugger.frame.XCompositeNode
import com.intellij.xdebugger.frame.XDebuggerTreeNodeHyperlink
import com.intellij.xdebugger.frame.XFullValueEvaluator
import com.intellij.xdebugger.frame.XValue
import com.intellij.xdebugger.frame.XValueChildrenList
import com.intellij.xdebugger.frame.XValueNode
import com.intellij.xdebugger.frame.XValuePlace
import com.intellij.xdebugger.frame.presentation.XValuePresentation
import com.intellij.xdebugger.impl.collection.visualizer.XDebuggerNodeLinkActionProvider
import com.intellij.xdebugger.impl.ui.tree.actions.XDebuggerTreeBackendOnlyActionBase
import com.intellij.xdebugger.impl.ui.tree.nodes.XValueNodeImpl
import com.intellij.xdebugger.impl.ui.tree.nodes.XValuePresentationUtil
import kotlinx.coroutines.CoroutineScope
import kotlin.coroutines.cancellation.CancellationException
import java.awt.event.MouseEvent
import java.util.concurrent.CompletableFuture
import java.util.concurrent.ExecutionException
import java.util.concurrent.TimeUnit
import java.util.concurrent.TimeoutException
import javax.swing.Icon

private val Log = logger<XDebuggerAccess>()

/**
 * Evaluates in the selected stack frame of a paused session through the IDE's debugger API (Rider's .NET debugger, or any other).
 * The debugger is called on the UI thread (Rider's protocol models live there), the reader waits on its background thread.
 */
class XDebuggerAccess(private val session: XDebugSession, private val isCancelled: () -> Boolean) : DebugAccess {
  /** What the debugger shows of a value: the type, the text (the full value of a long string when asked) and whether it has children. */
  private class Shown(val type: String?, val text: String, val hasChildren: Boolean)

  override fun evaluate(expression: String, full: Boolean): String = await(evaluated(expression, full), expression).text

  override fun evaluateNode(expression: String): DebugNode {
    val value = CompletableFuture<XValue>()
    val shown = evaluated(expression, true, value)
    return node(await(shown, expression), expression, value.getNow(null))
  }

  private fun evaluated(expression: String, full: Boolean, result: CompletableFuture<XValue>? = null): CompletableFuture<Shown> {
    val future = CompletableFuture<Shown>()
    later {
      try {
        val evaluator: XDebuggerEvaluator = session.currentStackFrame?.evaluator ?: throw DebugException("The program is not paused (no stack frame to evaluate in).")
        evaluator.evaluate(expression, object : XDebuggerEvaluator.XEvaluationCallback {
          override fun evaluated(value: XValue) {
            result?.complete(value)
            present(value, full, future)
          }

          override fun errorOccurred(errorMessage: String) {
            future.completeExceptionally(DebugException(errorMessage))
          }
        }, session.currentPosition)
      } catch (e: Exception) {
        future.completeExceptionally(e)
      }
    }
    return future
  }

  /** [value] (a node of the Variables or Watches) as the reader sees it: its text (the full value of a long string), type and children. */
  fun node(value: XValue, name: String): DebugNode = node(await(shownOf(value, true), "the shown value"), name, value)

  private fun node(shown: Shown, name: String, value: XValue?): DebugNode = DebugNode(name, shown.text, shown.type, shown.hasChildren && value != null, value)

  private fun shownOf(value: XValue, full: Boolean): CompletableFuture<Shown> {
    val future = CompletableFuture<Shown>()
    later {
      try {
        present(value, full, future)
      } catch (e: Exception) {
        future.completeExceptionally(e)
      }
    }
    return future
  }

  /**
   * The children of a node, as the Variables show them when it is expanded: pages are loaded while there are fewer than [max]
   * (the "N more" of the tree), then their presentations, all at once (Rider computes them on its backend).
   */
  override fun children(node: DebugNode, max: Int): List<DebugNode> {
    val parent = node.handle as? XValue ?: return emptyList()
    val values = ArrayList<Pair<String, XValue>>()
    val future = CompletableFuture<List<Pair<String, XValue>>>()
    fun done() {
      synchronized(values) { future.complete(ArrayList(values)) }
    }
    later {
      try {
        parent.computeChildren(object : XCompositeNode {
          override fun addChildren(children: XValueChildrenList, last: Boolean) {
            synchronized(values) {
              for (i in 0 until children.size())
                values.add(children.getName(i) to children.getValue(i))
            }
            if (last)
              done()
          }

          @Deprecated("Deprecated in the platform")
          override fun tooManyChildren(remaining: Int) {
            done()
          }

          override fun tooManyChildren(remaining: Int, addNextChildren: Runnable) {
            if (synchronized(values) { values.size } < max && !isCancelled())
              later { addNextChildren.run() }
            else
              done()
          }

          override fun setAlreadySorted(alreadySorted: Boolean) {}

          override fun setErrorMessage(errorMessage: String) {
            future.completeExceptionally(DebugException(errorMessage))
          }

          override fun setErrorMessage(errorMessage: String, link: XDebuggerTreeNodeHyperlink?) {
            future.completeExceptionally(DebugException(errorMessage))
          }

          override fun setMessage(message: String, icon: Icon?, attributes: SimpleTextAttributes, link: XDebuggerTreeNodeHyperlink?) {}

          override fun isObsolete(): Boolean = future.isDone || isCancelled()
        })
      } catch (e: Exception) {
        future.completeExceptionally(e)
      }
    }
    val children = await(future, "the elements of ${node.name}")
    val shown = children.map { (_, value) -> shownOf(value, false) }
    return children.mapIndexed { i, (name, value) -> node(await(shown[i], "element $name of ${node.name}"), name, value) }
  }

  /** What the debugger shows of a value: its presentation's text, or the full value of a long string when [full] (the "View" link of the debugger). */
  private fun present(value: XValue, full: Boolean, future: CompletableFuture<Shown>) {
    var fullValue: XFullValueEvaluator? = null
    var shown: Shown? = null
    fun finish() {
      val presented = shown ?: return
      val evaluator = fullValue
      if (!full || evaluator == null || looksComplete(presented.text)) {
        future.complete(presented)
        return
      }
      evaluator.startEvaluation(object : XFullValueEvaluator.XFullValueEvaluationCallback {
        override fun evaluated(fullValue: String) {
          future.complete(Shown(presented.type, fullValue, presented.hasChildren))
        }

        override fun errorOccurred(errorMessage: String) {
          future.complete(presented) // the shortened text: the chunks get smaller
        }

        override fun isObsolete(): Boolean = future.isDone
      })
    }
    value.computePresentation(object : XValueNode {
      override fun setPresentation(icon: Icon?, type: String?, value: String, hasChildren: Boolean) {
        if (isPlaceholder(value))
          return
        shown = Shown(type, value, hasChildren)
        later { finish() }
      }

      override fun setPresentation(icon: Icon?, presentation: XValuePresentation, hasChildren: Boolean) {
        val text = XValuePresentationUtil.computeValueText(presentation)
        if (isPlaceholder(text))
          return
        shown = Shown(presentation.type, text, hasChildren)
        // The full value evaluator may come right after the presentation
        later { finish() }
      }

      override fun setFullValueEvaluator(fullValueEvaluator: XFullValueEvaluator) {
        fullValue = fullValueEvaluator
      }

      override fun isObsolete(): Boolean = future.isDone || isCancelled()
    }, XValuePlace.TREE)
  }

  /** A string with both of its quotes (C#, JavaScript, Python; no "..." of a shortened one), or no string. */
  private fun looksComplete(text: String): Boolean {
    val t = text.trim().removePrefix("@")
    val quote = t.firstOrNull()
    if (quote != '"' && quote != '\'' && quote != '`')
      return !t.endsWith("...") && !t.endsWith("…")
    return t.length >= 2 && t.endsWith(quote)
  }

  private fun later(run: () -> Unit) = ApplicationManager.getApplication().invokeLater(run, ModalityState.any())

  private fun <T> await(future: CompletableFuture<T>, expression: String): T {
    val until = System.currentTimeMillis() + EvaluationTimeout
    while (true) {
      if (isCancelled())
        throw CancelledException()
      try {
        return future.get(100, TimeUnit.MILLISECONDS)
      } catch (_: TimeoutException) {
        if (System.currentTimeMillis() > until)
          throw DebugException("The debugger did not answer within ${EvaluationTimeout / 1000} seconds: $expression")
      } catch (e: ExecutionException) {
        val cause = e.cause ?: e
        throw if (cause is DebugException || cause is CancelledException) cause else DebugException(cause.message ?: cause.toString())
      }
    }
  }

  companion object {
    private const val EvaluationTimeout = 60_000L

    /** The text a debugger shows until it has computed the value (Rider) */
    fun isPlaceholder(text: String): Boolean = text.startsWith("Collecting data") || text.startsWith("Evaluating")
  }
}

/**
 * Reads the bytes of a value of the paused program in the background and shows them in the tool window.
 */
object DebuggerBytes {
  /** The paused session, null when there is none. */
  fun pausedSession(project: Project): XDebugSession? {
    val manager = XDebuggerManager.getInstance(project)
    val current = manager.currentSession
    if (current != null && current.isSuspended)
      return current
    return manager.debugSessions.firstOrNull { it.isSuspended }
  }

  /**
   * The language the session's debugger evaluates: of the selected frame's source file, the debugger's editors, then the debug process
   * (its class and base classes: NodeChromeDebugProcess, ChromeDebugProcess, JavaScriptDebugProcess).
   */
  fun languageOf(session: XDebugSession): DebugLanguage {
    val names = ArrayList<String?>()
    names.add(session.currentStackFrame?.sourcePosition?.file?.fileType?.name)
    names.add(runCatching { session.debugProcess.editorsProvider.fileType.name }.getOrNull())
    var type: Class<*>? = session.debugProcess.javaClass
    while (type != null && type != Any::class.java) {
      names.add(type.simpleName)
      type = type.superclass
    }
    return DebugLanguage.of(names)
  }

  /**
   * @param expression evaluated in the selected stack frame
   * @param shown the value of a node of the debugger (a variable without an expression, or when evaluating fails): its elements, or the text it
   * shows, may hold the bytes
   */
  fun read(project: Project, session: XDebugSession, expression: String?, shown: XValue?) {
    val title = expression ?: "value"
    val language = languageOf(session)
    object : Task.Backgroundable(project, "Reading $title as MsgPack", true) {
      private var result: ReadResult? = null
      private var error: String? = null

      override fun run(indicator: ProgressIndicator) {
        val options = readOptions(project, indicator, ExplorerSettings.getInstance().state.maxBytes) { message -> confirm(project, message) }
        val access = XDebuggerAccess(session) { indicator.isCanceled }
        try {
          result = DebugBytes.read(access, language, expression, options, shown?.let { access.node(it, title) })
        } catch (_: CancelledException) {
        } catch (e: Exception) {
          Log.info("Reading $title as MsgPack ($language): ${e.message}")
          error = DebugBytes.messageOf(e)
        }
      }

      override fun onSuccess() {
        val read = result
        if (read != null) {
          ExplorerToolWindow.showBytes(project, "$title (${read.description})", read.bytes, read.warning)
          return
        }
        val message = error ?: return // cancelled
        Messages.showErrorDialog(project, "$title could not be read as MsgPack bytes:\n$message", "MsgPack Explorer")
      }
    }.queue()
  }

  /** A value of the Variables, Watches or a hover popup: the expression of a member (this._buffer.Data) comes from the debugger, a local's is its name. */
  fun readValue(project: Project, value: XValue, name: String) {
    val session = pausedSession(project)
    if (session == null) {
      Messages.showInfoMessage(project, "The program is not paused.", "MsgPack Explorer")
      return
    }
    value.calculateEvaluationExpression()
      .onSuccess { expression -> read(project, session, expression?.expression?.takeIf { it.isNotBlank() } ?: name, value) }
      .onError { read(project, session, name, value) }
  }

  /**
   * A type the reader reads without asking (no strings: most are not bytes, no streams other than MemoryStream: reading may consume them),
   * as the debugger shows it: byte[], System.Byte[], Memory<byte>, System.ReadOnlyMemory<System.Byte>... (also Java's byte[] for other languages);
   * Uint8Array(16), Buffer, ArrayBuffer... in JavaScript; bytes, bytearray, memoryview, BytesIO in Python.
   */
  fun isByteType(type: String?, language: DebugLanguage = DebugLanguage.DotNet): Boolean {
    if (type.isNullOrBlank())
      return false
    when (language) {
      DebugLanguage.JavaScript -> return leadingName(type) in JavaScriptTypes
      DebugLanguage.Python -> return leadingName(type) in PythonTypes
      else -> {}
    }
    val t = type.replace(" ", "").replace("System.", "").lowercase().removePrefix("{").removeSuffix("}") // Rider: {ReadDifferences}
    if (ByteArray.matches(t))
      return true
    val generic = ByteGeneric.matchEntire(t)
    if (generic != null)
      return generic.groupValues[1].substringAfterLast('.') in ByteCollections
    return t.substringAfterLast('.') in ByteTypes
  }

  private val ByteArray = Regex("""byte\[\d*]""")
  private val ByteGeneric = Regex("""([\w.]+)<byte>""")
  private val ByteCollections = setOf("memory", "readonlymemory", "arraysegment", "list", "immutablearray", "readonlysequence", "ienumerable",
    "ireadonlylist", "ilist", "icollection", "ireadonlycollection")
  private val ByteTypes = setOf("memorystream", "httpcontent", "bytearraycontent", "readonlymemorycontent", "httpresponsemessage")
  private val JavaScriptTypes = setOf("uint8array", "uint8clampedarray", "int8array", "buffer", "arraybuffer", "sharedarraybuffer", "dataview")
  private val PythonTypes = setOf("bytes", "bytearray", "memoryview", "bytesio")

  /** The name a type or a value's text starts with, without its namespace: Uint8Array for "Uint8Array(16) [1, 2, ...]", BytesIO for "io.BytesIO" */
  private fun leadingName(type: String): String =
    LeadingName.find(type.trim().removePrefix("{"))?.value?.substringAfterLast('.')?.lowercase() ?: ""

  private val LeadingName = Regex("""^[A-Za-z_$][\w$.]*""")

  /** How the reader reads in a background task: the chunk size of the settings, progress and cancelling in [indicator], strings parsed by the inspector. */
  fun readOptions(project: Project, indicator: ProgressIndicator, maxBytes: Int, confirmConsume: (String) -> Boolean): ReadOptions = ReadOptions(
    chunkSize = ExplorerSettings.getInstance().state.chunkSize,
    maxBytes = maxBytes,
    confirmConsume = confirmConsume,
    progress = { read, total ->
      indicator.text2 = if (total > 0) "$read of $total bytes" else "$read bytes"
      if (total > 0) {
        indicator.isIndeterminate = false
        indicator.fraction = read.toDouble() / total
      }
    },
    isCancelled = { indicator.isCanceled },
    parseText = { text -> InspectorService.getInstance().client().parse(text).get() })

  /** Asked on the UI thread, the reader waits for the answer. */
  fun confirm(project: Project, message: String): Boolean {
    var answer = false
    ApplicationManager.getApplication().invokeAndWait({
      answer = Messages.showOkCancelDialog(project, message, "MsgPack Explorer", "Read It", Messages.getCancelButton(), Messages.getWarningIcon()) == Messages.OK
    }, ModalityState.any())
    return answer
  }
}

/**
 * View as MsgPack in the context menu of the debugger's Variables and Watches.
 * On the debugger's backend value, as Rider's own actions of this menu: the tree holds frontend values (split debugger), and
 * XDebuggerTreeActionBase's node did not show the action for Rider's .NET values.
 */
class ViewVariableAction : XDebuggerTreeBackendOnlyActionBase() {
  override fun perform(value: XValue, nodeName: String, e: AnActionEvent) {
    DebuggerBytes.readValue(e.project ?: return, value, nodeName)
  }

  override fun isEnabled(value: XValue, nodeName: String?, e: AnActionEvent): Boolean = e.project != null

  override fun getActionUpdateThread(): ActionUpdateThread = ActionUpdateThread.BGT
}

/**
 * The "View as MsgPack" link after the value of a byte[] (and the other types of [DebuggerBytes.isByteType]) in the Variables and Watches.
 * A node shows one link, of the first provider that returns one: this one goes first (order="first") and, when another provider has a link
 * for the value, shows a menu with both on that link. Not for Rider's .NET values: they get their links from [RiderMsgPackLinkProvider].
 */
class MsgPackNodeLinkProvider : XDebuggerNodeLinkActionProvider {
  override suspend fun CoroutineScope.provideHyperlink(project: Project, node: XValueNodeImpl): XDebuggerTreeNodeHyperlink? {
    val session = XDebuggerManager.getInstance(project).currentSession
    val language = session?.let { DebuggerBytes.languageOf(it) } ?: DebugLanguage.Other
    if (MsgPackLink.inRider && language == DebugLanguage.DotNet)
      return null
    val presentation = node.valuePresentation ?: return null
    val shown = SimpleColoredText().also { XValueNodeImpl.buildText(presentation, it, false) }.toString()
    if (!DebuggerBytes.isByteType(presentation.type, language) && !DebuggerBytes.isByteType(shown, language) && !DebuggerBytes.isByteType(node.rawValue, language))
      return null
    val name = node.name ?: return null
    return MsgPackLink.create(project, node.valueContainer, name, otherLink(project, node))
  }

  /** The link another provider has for the node. */
  private suspend fun CoroutineScope.otherLink(project: Project, node: XValueNodeImpl): XDebuggerTreeNodeHyperlink? {
    for (provider in LinkProviders.extensionList) {
      if (provider is MsgPackNodeLinkProvider)
        continue
      val link = MsgPackLink.ask(provider.javaClass) { with(provider) { provideHyperlink(project, node) } }
      if (link != null)
        return link
    }
    return null
  }

  private companion object {
    val LinkProviders = ExtensionPointName.create<XDebuggerNodeLinkActionProvider>("com.intellij.xdebugger.nodeLinkActionProvider")
  }
}

/**
 * The .NET type of a value of Rider's debugger (the runtime type, else the declared one), e.g. byte[]; null for other values. Only Rider has
 * it (RiderValueTypes, registered in lsmsgpack-rider.xml): the main plugin does not reference Rider's classes, which the plugin verifier
 * reports as missing in the other IDEs.
 */
interface DotNetValueTypes {
  fun typeOf(value: XValue): String?
}

/** The link of View as MsgPack, alone or with another provider's link (Rider's Explore of collections) in a menu. */
object MsgPackLink {
  private const val ViewText = "View as MsgPack"

  /** Rider gives its .NET values their links itself (rider.debugger.link.provider), before the platform's providers are asked. */
  val inRider: Boolean by lazy { ApplicationManager.getApplication().extensionArea.hasExtensionPoint("com.intellij.rider.debugger.link.provider") }

  fun create(project: Project, value: XValue, name: String, other: XDebuggerTreeNodeHyperlink?): XDebuggerTreeNodeHyperlink {
    val view = { DebuggerBytes.readValue(project, value, name) }
    if (other == null) {
      return object : XDebuggerTreeNodeHyperlink(ViewText) {
        override fun onClick(event: MouseEvent?) {
          view()
          event?.consume()
        }
      }
    }
    return object : XDebuggerTreeNodeHyperlink("${other.linkText.trim()} \u25BE") {
      override fun getLinkTooltip(): String? = other.linkTooltip

      override fun getLinkIcon(): Icon? = other.linkIcon

      override fun getTextAttributes(): SimpleTextAttributes = other.textAttributes

      override fun alwaysOnScreen(): Boolean = other.alwaysOnScreen()

      override fun onClick(event: MouseEvent?) {
        val popup = JBPopupFactory.getInstance().createPopupChooserBuilder(listOf(other.linkText.trim(), ViewText))
          .setItemChosenCallback { chosen -> if (chosen == ViewText) view() else other.onClick(event) }
          .createPopup()
        if (event != null) {
          popup.show(RelativePoint(event))
          event.consume()
        } else
          popup.showInFocusCenter()
      }
    }
  }

  /** Another provider's link, null when it fails. */
  suspend fun ask(provider: Class<*>, link: suspend () -> XDebuggerTreeNodeHyperlink?): XDebuggerTreeNodeHyperlink? = try {
    link()
  } catch (e: CancellationException) {
    throw e
  } catch (e: Exception) {
    Log.info("Link provider ${provider.name}: ${e.message}")
    null
  }
}

/** View as MsgPack in the editor's context menu while the program is paused: the selection, or the expression under the caret. */
class ViewAtCursorAction : DumbAwareAction() {
  override fun actionPerformed(e: AnActionEvent) {
    val project = e.project ?: return
    val editor = e.getData(CommonDataKeys.EDITOR) ?: return
    val session = DebuggerBytes.pausedSession(project) ?: return
    val expression = editor.selectionModel.selectedText?.trim()?.takeIf { it.isNotEmpty() } ?: run {
      val caret = editor.caretModel.logicalPosition
      val document = editor.document
      if (caret.line >= document.lineCount)
        return@run null
      val line = document.getText(com.intellij.openapi.util.TextRange(document.getLineStartOffset(caret.line), document.getLineEndOffset(caret.line)))
      DebugBytes.expressionAt(line, caret.column)
    }
    if (expression == null) {
      Messages.showInfoMessage(project, "Put the caret on a variable or select an expression.", "MsgPack Explorer")
      return
    }
    DebuggerBytes.read(project, session, expression, null)
  }

  override fun update(e: AnActionEvent) {
    val project = e.project
    e.presentation.isEnabledAndVisible = project != null && e.getData(CommonDataKeys.EDITOR) != null && DebuggerBytes.pausedSession(project) != null
  }

  override fun getActionUpdateThread(): ActionUpdateThread = ActionUpdateThread.EDT
}

/** Inspect Expression...: any expression of the paused program (Tools | MsgPack Explorer, and the editor's context menu). */
class InspectExpressionAction : DumbAwareAction() {
  override fun actionPerformed(e: AnActionEvent) {
    val project = e.project ?: return
    val session = DebuggerBytes.pausedSession(project)
    if (session == null) {
      Messages.showInfoMessage(project, "Pause the program in the debugger first.", "MsgPack Explorer")
      return
    }
    val initial = e.getData(CommonDataKeys.EDITOR)?.selectionModel?.selectedText?.trim()
    val expression = Messages.showInputDialog(project,
      "An expression of the paused program: byte[], Stream, List<byte>, Memory<byte>, HttpContent (.NET); Uint8Array, Buffer, ArrayBuffer (JavaScript); " +
        "bytes, bytearray, BytesIO (Python); an array of bytes in any language, or a string holding the bytes (base64, hex)",
      "Inspect Expression as MsgPack", null, initial, null)?.trim()
    if (expression.isNullOrEmpty())
      return
    DebuggerBytes.read(project, session, expression, null)
  }

  override fun update(e: AnActionEvent) {
    val project = e.project
    e.presentation.isVisible = project != null
    e.presentation.isEnabled = project != null && DebuggerBytes.pausedSession(project) != null
  }

  override fun getActionUpdateThread(): ActionUpdateThread = ActionUpdateThread.EDT
}
