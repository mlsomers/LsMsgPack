package lsmsgpack.explorer

import com.google.gson.GsonBuilder
import com.google.gson.JsonArray
import com.google.gson.JsonObject
import com.intellij.execution.configurations.RunConfiguration
import com.intellij.openapi.ide.CopyPasteManager
import com.intellij.openapi.Disposable
import com.intellij.openapi.actionSystem.ActionUpdateThread
import com.intellij.openapi.actionSystem.AnActionEvent
import com.intellij.openapi.application.ApplicationInfo
import com.intellij.openapi.application.ApplicationManager
import com.intellij.openapi.application.ApplicationNamesInfo
import com.intellij.openapi.application.ModalityState
import com.intellij.openapi.components.Service
import com.intellij.openapi.components.service
import com.intellij.openapi.components.serviceOrNull
import com.intellij.openapi.diagnostic.logger
import com.intellij.openapi.progress.ProgressIndicator
import com.intellij.openapi.progress.Task
import com.intellij.openapi.project.DumbAwareAction
import com.intellij.openapi.project.Project
import com.intellij.openapi.project.ProjectCloseListener
import com.intellij.openapi.project.ProjectManager
import com.intellij.openapi.startup.ProjectActivity
import com.intellij.openapi.ui.Messages
import com.intellij.openapi.ui.popup.JBPopupFactory
import com.intellij.openapi.util.SystemInfo
import com.intellij.openapi.wm.IdeFocusManager
import com.intellij.ui.SimpleColoredText
import com.intellij.ui.SimpleTextAttributes
import com.intellij.xdebugger.XDebugSession
import com.intellij.xdebugger.XDebuggerManager
import com.intellij.xdebugger.frame.XCompositeNode
import com.intellij.xdebugger.frame.XDebuggerTreeNodeHyperlink
import com.intellij.xdebugger.frame.XFullValueEvaluator
import com.intellij.xdebugger.frame.XStackFrame
import com.intellij.xdebugger.frame.XValue
import com.intellij.xdebugger.frame.XValueChildrenList
import com.intellij.xdebugger.frame.XValueNode
import com.intellij.xdebugger.frame.XValuePlace
import com.intellij.xdebugger.frame.presentation.XValuePresentation
import com.intellij.xdebugger.impl.ui.tree.nodes.XValuePresentationUtil
import java.awt.datatransfer.StringSelection
import java.nio.file.Files
import java.nio.file.Path
import java.util.Base64
import java.util.concurrent.CompletableFuture
import java.util.concurrent.ExecutionException
import java.util.concurrent.TimeUnit
import java.util.concurrent.TimeoutException
import javax.swing.Icon

private val Log = logger<McpService>()

/**
 * MsgPack for AI agents: the bridge that lets the MCP server (lsmsgpack-mcp, started by an agent such as Claude Code or Junie) read bytes
 * from the debugger of this IDE, as the VS Code extension and the Visual Studio package do. One bridge for all open projects: the lock file
 * lists their folders, the server picks the IDE whose folder holds its working directory.
 */
@Service(Service.Level.APP)
class McpService : Disposable {
  private var bridge: BridgeServer? = null

  init {
    val connection = ApplicationManager.getApplication().messageBus.connect(this)
    connection.subscribe(ExplorerSettings.Changed, ExplorerSettings.Listener { sync() })
    connection.subscribe(ProjectCloseListener.TOPIC, object : ProjectCloseListener {
      override fun projectClosing(project: Project) = sync(closing = project)
    })
  }

  /** Starts or stops the bridge as the settings say, and writes the open projects (but [closing]) into the lock file. */
  @Synchronized
  fun sync(closing: Project? = null) {
    if (!ExplorerSettings.getInstance().state.mcpEnabled) {
      stop()
      return
    }
    val current = bridge
    if (current != null) {
      current.updateWorkspaceFolders(workspaceFolders(closing))
      return
    }
    try {
      val started = BridgeServer(DebuggerHandler())
      started.writeLockFile(LockInfo(ideId, ideName, ProcessHandle.current().pid(), workspaceFolders()))
      bridge = started
    } catch (e: Exception) {
      Log.warn("MsgPack Explorer could not start the debugger bridge for AI agents", e)
    }
  }

  @Synchronized
  private fun stop() {
    bridge?.close()
    bridge = null
  }

  /** The port of the bridge, null while it does not run (tests). */
  val port: Int? @Synchronized get() = bridge?.port

  override fun dispose() = stop()

  companion object {
    fun getInstance(): McpService = service()

    /** "rider", or "jetbrains" in the other IDEs: what an agent passes as ide to pick this one when several run */
    val ideId: String get() = if (MsgPackLink.inRider) "rider" else "jetbrains"

    val ideName: String get() = "${ApplicationNamesInfo.getInstance().fullProductName} ${ApplicationInfo.getInstance().fullVersion}"

    fun workspaceFolders(closing: Project? = null): List<String> = ProjectManager.getInstance().openProjects
      .filter { !it.isDisposed && !it.isDefault && it != closing }
      .mapNotNull { it.basePath }
      .distinct()
  }
}

/** Starts the bridge with the first project (an application service is created when it is first used). */
class McpStartup : ProjectActivity {
  override suspend fun execute(project: Project) = McpService.getInstance().sync()
}

/**
 * Answers the MCP server with the debugger: the paused session of the project last focused (else of any project) and its selected stack frame,
 * as the Variables view shows them. The debugger is called on the UI thread, the bridge's thread waits.
 */
private class DebuggerHandler : BridgeHandler {
  override fun status(): StatusResult = onEdt {
    val projects = projects()
    val paused = pausedSession(projects)
    val active = paused ?: projects.firstNotNullOfOrNull { XDebuggerManager.getInstance(it).currentSession }
    val sessions = projects.flatMap { XDebuggerManager.getInstance(it).debugSessions.asList() }
      .map { SessionInfo(System.identityHashCode(it).toString(), it.sessionName, typeOf(it), it == active) }
    StatusResult(McpService.ideId, McpService.ideName, McpService.workspaceFolders(), sessions, paused?.let { frameInfo(it) }, expressions())
  }

  override fun locals(maxVariables: Int): LocalsResult {
    val (frame, info) = onEdt {
      val projects = projects()
      val session = pausedSession(projects) ?: throw IllegalStateException(
        if (projects.any { XDebuggerManager.getInstance(it).debugSessions.isNotEmpty() }) "No stack frame is selected: pause the program (e.g. at a breakpoint) first." else "There is no debug session.")
      val frame = session.currentStackFrame ?: throw IllegalStateException("No stack frame is selected: pause the program (e.g. at a breakpoint) first.")
      frame to frameInfo(session)
    }
    val children = children(frame)
    val shown = children.values.take(maxVariables)
    // All presentations at once: Rider computes them on its backend
    val until = System.currentTimeMillis() + PresentationTimeout
    val presentations = onEdt { shown.map { presentation(it.second) } }
    val presented = presentations.map {
      try {
        it.get(maxOf(1, until - System.currentTimeMillis()), TimeUnit.MILLISECONDS)
      } catch (_: Exception) {
        null // listed without its type and value
      }
    }
    // Rider presents objects without a type (the value text is "byte[109]"), its values know their .NET type
    val dotNetTypes = serviceOrNull<DotNetValueTypes>()?.let { types -> onEdt { shown.map { runCatching { types.typeOf(it.second) }.getOrNull() } } }
    val variables = shown.mapIndexed { i, (name, _) ->
      val type = (presented[i]?.first?.takeIf { it.isNotBlank() } ?: dotNetTypes?.get(i))?.let { unbraced(it) }
      // An object's value text is its type name ({DebugCycleTests}): only the type is listed
      val value = presented[i]?.second?.takeIf { type == null || unbraced(it) != type }
      VariableInfo("Locals", name, type, value, name)
    }
    return LocalsResult(info, variables, children.truncated || children.values.size > maxVariables)
  }

  override fun read(request: ReadRequest): ReadResponse {
    val settings = ExplorerSettings.getInstance().state
    if (!settings.mcpAllowAnyExpression && !BridgeServer.isSimplePath(request.expression))
      throw IllegalArgumentException("Only variable and member paths are read for AI agents (e.g. buffer, this._payload, items[2].Data), not \"${request.expression}\". " +
        "Settings | Tools | MsgPack Explorer allows any expression.")
    val (session, language) = onEdt { pausedSession(projects())?.let { it to DebuggerBytes.languageOf(it) } }
      ?: throw IllegalStateException("The program is not paused: pause it (e.g. at a breakpoint) first.")
    if (request.schemaId != null && language != DebugLanguage.DotNet)
      throw IllegalArgumentException("A SchemaStore can only be read from a .NET program.")
    val expression = request.schemaId?.let { BridgeServer.schemaExpression(request.expression, it) } ?: request.expression
    val maxBytes = minOf(request.maxBytes ?: Int.MAX_VALUE, settings.maxBytes)

    val future = CompletableFuture<ReadResult>()
    ApplicationManager.getApplication().invokeLater({
      object : Task.Backgroundable(session.project, "An AI agent reads ${request.expression} as MsgPack", true) {
        override fun run(indicator: ProgressIndicator) {
          // A stream that cannot seek is consumed: the user decides, not the agent
          val options = DebuggerBytes.readOptions(project, indicator, maxBytes) { message ->
            DebuggerBytes.confirm(project, "An AI agent (MCP) asks to read ${request.expression}. $message")
          }
          try {
            future.complete(DebugBytes.read(XDebuggerAccess(session) { indicator.isCanceled }, language, expression, options))
          } catch (_: CancelledException) {
            future.completeExceptionally(DebugException("The user cancelled reading the value."))
          } catch (e: Exception) {
            future.completeExceptionally(e)
          }
        }

        override fun onCancel() {
          future.completeExceptionally(DebugException("The user cancelled reading the value."))
        }
      }.queue()
    }, ModalityState.any())
    val result = try {
      future.get(ReadTimeout, TimeUnit.MINUTES)
    } catch (e: ExecutionException) {
      throw e.cause ?: e
    } catch (_: TimeoutException) {
      throw DebugException("Reading ${request.expression} took longer than $ReadTimeout minutes.")
    }
    return ReadResponse(Base64.getEncoder().encodeToString(result.bytes), result.description, result.bytes.size, session.sessionName, result.warning)
  }

  private fun expressions(): String = if (ExplorerSettings.getInstance().state.mcpAllowAnyExpression) "any" else "paths"

  /** The open projects, the one focused last first. */
  private fun projects(): List<Project> {
    val open = ProjectManager.getInstance().openProjects.filter { !it.isDisposed && !it.isDefault }
    val focused = IdeFocusManager.getGlobalInstance().lastFocusedFrame?.project
    return if (focused != null && focused in open) listOf(focused) + (open - focused) else open
  }

  private fun pausedSession(projects: List<Project>): XDebugSession? = projects.firstNotNullOfOrNull { DebuggerBytes.pausedSession(it) }

  private fun typeOf(session: XDebugSession): String =
    (session.runProfile as? RunConfiguration)?.type?.displayName ?: session.debugProcess.javaClass.simpleName

  /** The selected frame as the Frames view shows it, e.g. "Main():12, Program" */
  private fun frameInfo(session: XDebugSession): FrameInfo? {
    val frame = session.currentStackFrame ?: return null
    val text = SimpleColoredText().also { frame.customizePresentation(it) }.toString().trim()
    val position = frame.sourcePosition
    return FrameInfo(text.ifEmpty { "(selected frame)" }, position?.file?.presentableUrl, position?.line?.let { it + 1 }, session.sessionName)
  }

  /** Rider shows some types in braces ({byte[]}) */
  private fun unbraced(type: String): String = type.trim().let { if (it.startsWith("{") && it.endsWith("}")) it.substring(1, it.length - 1) else it }

  private class Children(val values: List<Pair<String, XValue>>, val truncated: Boolean)

  /** The values of the frame (locals, arguments, this); groups such as static members are left out, as VS Code leaves out expensive scopes. */
  private fun children(frame: XStackFrame): Children {
    val values = ArrayList<Pair<String, XValue>>()
    val future = CompletableFuture<Children>()
    onEdt {
      frame.computeChildren(object : XCompositeNode {
        override fun addChildren(children: XValueChildrenList, last: Boolean) {
          synchronized(values) {
            for (i in 0 until children.size())
              values.add(children.getName(i) to children.getValue(i))
            if (last)
              future.complete(Children(ArrayList(values), false))
          }
        }

        @Deprecated("Deprecated in the platform")
        override fun tooManyChildren(remaining: Int) {
          synchronized(values) { future.complete(Children(ArrayList(values), true)) }
        }

        override fun tooManyChildren(remaining: Int, addNextChildren: Runnable) {
          synchronized(values) { future.complete(Children(ArrayList(values), true)) }
        }

        override fun setAlreadySorted(alreadySorted: Boolean) {}

        override fun setErrorMessage(errorMessage: String) {
          future.completeExceptionally(DebugException(errorMessage))
        }

        override fun setErrorMessage(errorMessage: String, link: XDebuggerTreeNodeHyperlink?) {
          future.completeExceptionally(DebugException(errorMessage))
        }

        override fun setMessage(message: String, icon: Icon?, attributes: SimpleTextAttributes, link: XDebuggerTreeNodeHyperlink?) {}

        override fun isObsolete(): Boolean = future.isDone
      })
    }
    return try {
      future.get(ChildrenTimeout, TimeUnit.MILLISECONDS)
    } catch (e: ExecutionException) {
      throw e.cause ?: e
    } catch (_: TimeoutException) {
      synchronized(values) { Children(ArrayList(values), true) }
    }
  }

  /** The type and the value text of [value], once the debugger has computed it (not its "Collecting data..." placeholder). */
  private fun presentation(value: XValue): CompletableFuture<Pair<String?, String>> {
    val future = CompletableFuture<Pair<String?, String>>()
    value.computePresentation(object : XValueNode {
      override fun setPresentation(icon: Icon?, type: String?, value: String, hasChildren: Boolean) {
        if (!XDebuggerAccess.isPlaceholder(value))
          future.complete(type to value)
      }

      override fun setPresentation(icon: Icon?, presentation: XValuePresentation, hasChildren: Boolean) {
        val text = XValuePresentationUtil.computeValueText(presentation)
        if (!XDebuggerAccess.isPlaceholder(text))
          future.complete(presentation.type to text)
      }

      override fun setFullValueEvaluator(fullValueEvaluator: XFullValueEvaluator) {}

      override fun isObsolete(): Boolean = future.isDone
    }, XValuePlace.TREE)
    return future
  }

  private companion object {
    const val ChildrenTimeout = 15_000L
    const val PresentationTimeout = 10_000L
    /** Large values take many evaluations, a stream that cannot seek waits for the user (the server waits 5 minutes) */
    const val ReadTimeout = 6L

    /** Runs [compute] on the UI thread (also in a modal dialog) and waits for it. */
    fun <T> onEdt(compute: () -> T): T {
      val application = ApplicationManager.getApplication()
      if (application.isDispatchThread)
        return compute()
      val future = CompletableFuture<T>()
      application.invokeLater({
        try {
          future.complete(compute())
        } catch (e: Throwable) {
          future.completeExceptionally(e)
        }
      }, ModalityState.any())
      return try {
        future.get(30, TimeUnit.SECONDS)
      } catch (e: ExecutionException) {
        throw e.cause ?: e
      } catch (_: TimeoutException) {
        throw DebugException("The IDE did not answer within 30 seconds.")
      }
    }
  }
}

/**
 * The configuration for MCP clients (Claude Code, Junie, the AI Assistant, Cursor...): they start the server themselves, it finds this IDE
 * through the lock file. The .NET tool when it is installed (dotnet tool install -g LsMsgPack.Mcp), else the server that comes with the plugin.
 */
object McpConfiguration {
  class Choice(val label: String, val text: String) {
    override fun toString(): String = label
  }

  /** The command line of the server: the .NET tool, or dotnet with the plugin's LsMsgPackMcp.dll. */
  fun command(): List<String> {
    BridgeServer.findMcpTool()?.let { return listOf(it) }
    val configured = ExplorerSettings.getInstance().state.dotnetPath ?: ""
    // dotnet on the PATH before Rider's runtime: the path of Rider's changes with every update of the IDE
    val dotnet = when {
      configured.isNotBlank() -> configured.trim()
      InspectorService.dotnetOnPath() != null -> "dotnet"
      else -> InspectorService.findDotnet("")
    }
    return listOf(dotnet, InspectorService.mcpAssembly().toString())
  }

  fun choices(command: List<String>, windows: Boolean = SystemInfo.isWindows): List<Choice> {
    val server = JsonObject().apply {
      addProperty("command", command[0])
      if (command.size > 1)
        add("args", JsonArray().also { args -> command.drop(1).forEach { args.add(it) } })
    }
    val pretty = GsonBuilder().setPrettyPrinting().disableHtmlEscaping().create()
    val json = pretty.toJson(JsonObject().apply { add("mcpServers", JsonObject().apply { add("lsmsgpack", server) }) })
    val typed = JsonObject().apply { addProperty("type", "stdio"); server.entrySet().forEach { (k, v) -> add(k, v) } }
    val visualStudio = pretty.toJson(JsonObject().apply { add("servers", JsonObject().apply { add("lsmsgpack", typed) }) })
    val commandLine = command.joinToString(" ") { quote(it, windows) }
    return listOf(
      Choice("Claude Code (claude mcp add, run it in a terminal)", "claude mcp add lsmsgpack -- $commandLine"),
      Choice("JSON (mcpServers): Junie, AI Assistant, Claude Desktop, Cursor and others", json),
      Choice("VS Code and Visual Studio (servers, .mcp.json)", visualStudio),
      Choice("Command line (decode a file in a terminal)", "$commandLine decode <file.msgpack>"))
  }

  /**
   * Windows paths cannot contain double quotes. POSIX shells take everything between single quotes literally (backslashes and $ too),
   * a single quote ends the quoted text, is written quoted by double quotes and the quoting starts again.
   */
  fun quote(text: String, windows: Boolean): String {
    if (windows)
      return if (Regex("""[\s'&()^]""").containsMatchIn(text)) "\"$text\"" else text
    return if (Regex("""[^\w@%+=:,./-]""").containsMatchIn(text)) "'${text.replace("'", "'\"'\"'")}'" else text
  }

  fun copy(project: Project?) {
    val command = try {
      command()
    } catch (e: Exception) {
      Messages.showErrorDialog(project, e.message ?: e.toString(), "MsgPack Explorer")
      return
    }
    val tool = command.size == 1
    JBPopupFactory.getInstance().createPopupChooserBuilder(choices(command))
      .setTitle(if (tool) "Copy the MCP Server Configuration (the lsmsgpack-mcp .NET Tool) For" else "Copy the MCP Server Configuration For")
      .setItemChosenCallback { choice ->
        CopyPasteManager.getInstance().setContents(StringSelection(choice.text))
        val message = if (tool)
          "Copied. It uses the lsmsgpack-mcp .NET tool, so it stays valid when the plugin or the IDE is updated (update the tool with dotnet tool update -g LsMsgPack.Mcp)."
        else if (!Files.isRegularFile(Path.of(command[1])))
          "Copied, but ${command[1]} is missing."
        else
          "Copied. The path is in the plugin's folder of this version of the IDE: copy it again after a major update of the IDE, or install the .NET tool " +
            "(dotnet tool install -g LsMsgPack.Mcp) and copy the configuration once more, it then stays valid."
        Messages.showInfoMessage(project, message, "MsgPack Explorer")
      }
      .createPopup()
      .let { popup -> if (project != null) popup.showCenteredInCurrentWindow(project) else popup.showInFocusCenter() }
  }
}

/** Tools | MsgPack Explorer | Copy MCP Server Configuration... */
class CopyMcpConfigurationAction : DumbAwareAction() {
  override fun actionPerformed(e: AnActionEvent) = McpConfiguration.copy(e.project)

  override fun getActionUpdateThread(): ActionUpdateThread = ActionUpdateThread.BGT
}
