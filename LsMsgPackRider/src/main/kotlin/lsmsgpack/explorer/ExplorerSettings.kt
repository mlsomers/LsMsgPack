package lsmsgpack.explorer

import com.intellij.openapi.application.ApplicationManager
import com.intellij.openapi.components.BaseState
import com.intellij.openapi.components.Service
import com.intellij.openapi.components.SettingsCategory
import com.intellij.openapi.components.SimplePersistentStateComponent
import com.intellij.openapi.components.State
import com.intellij.openapi.components.Storage
import com.intellij.openapi.components.service
import com.intellij.util.messages.Topic

/**
 * How the explorers read data (as the settings of the other explorers: limit, endianness, keep processing after errors, LsMsgPack extensions),
 * the search's match case, when the objects are shown and the .NET runtime. Kept in lsmsgpack-explorer.xml of the IDE's options.
 */
@Service(Service.Level.APP)
@State(name = "LsMsgPackExplorer", storages = [Storage("lsmsgpack-explorer.xml")], category = SettingsCategory.TOOLS)
class ExplorerSettings : SimplePersistentStateComponent<ExplorerSettings.Options>(Options()) {
  class Options : BaseState() {
    /** 0: no limit */
    var displayLimit by property(1000L)
    var endian by string(DefaultEndian)
    var continueOnError by property(false)
    var lsMsgPackExtensions by property(true)
    var matchCase by property(false)
    /** certain, high, medium or low */
    var showObjectsAt by string("high")
    /** The most bytes read from the debugged program */
    var maxBytes by property(16 * 1024 * 1024)
    /** Bytes per evaluation in the debugger (as base64), smaller when the debugger shortens long strings */
    var chunkSize by property(49152)
    /** Empty: Rider's own runtime, else dotnet on the PATH */
    var dotnetPath by string("")
    /** The bridge for AI agents: the MCP server (lsmsgpack-mcp) reads bytes from the debugger of this IDE */
    var mcpEnabled by property(true)
    /** Agents may read any expression, not only variable and member paths (an application setting: no project can turn it on) */
    var mcpAllowAnyExpression by property(false)
  }

  /** The settings of a load, with the objects shown, hidden or as the data looks ("auto"). */
  fun loadSettings(objects: String): LoadSettings {
    val options = state
    return LoadSettings(
      continueOnError = options.continueOnError,
      endian = options.endian ?: DefaultEndian,
      displayLimit = options.displayLimit,
      objects = objects,
      showObjectsAt = options.showObjectsAt ?: "high",
      lsMsgPackExtensions = options.lsMsgPackExtensions)
  }

  /** Tells the open explorers that the settings changed (they read their data again). */
  fun changed() {
    ApplicationManager.getApplication().messageBus.syncPublisher(Changed).settingsChanged()
  }

  fun interface Listener {
    fun settingsChanged()
  }

  companion object {
    const val DefaultEndian = "SwapIfCurrentSystemIsLittleEndian"

    @JvmField
    @Topic.AppLevel
    val Changed: Topic<Listener> = Topic(Listener::class.java, Topic.BroadcastDirection.NONE)

    fun getInstance(): ExplorerSettings = service()
  }
}
