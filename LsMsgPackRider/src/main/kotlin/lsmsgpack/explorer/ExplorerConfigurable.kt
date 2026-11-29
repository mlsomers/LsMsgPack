package lsmsgpack.explorer

import com.intellij.openapi.fileChooser.FileChooserDescriptorFactory
import com.intellij.openapi.options.BoundConfigurable
import com.intellij.openapi.ui.DialogPanel
import com.intellij.ui.dsl.builder.AlignX
import com.intellij.ui.dsl.builder.bindIntText
import com.intellij.ui.dsl.builder.bindItem
import com.intellij.ui.dsl.builder.bindSelected
import com.intellij.ui.dsl.builder.bindText
import com.intellij.ui.dsl.builder.panel
import com.intellij.ui.dsl.listCellRenderer.textListCellRenderer

/**
 * Settings | Tools | MsgPack Explorer: the .NET runtime, reading from the debugger (also for AI agents) and when the objects are shown. The other settings are in the explorer's toolbar.
 */
class ExplorerConfigurable : BoundConfigurable("MsgPack Explorer") {
  private val options = ExplorerSettings.getInstance().state

  override fun createPanel(): DialogPanel {
    val found = InspectorService.findDotnet("")
    return panel {
      row(".NET runtime:") {
        textFieldWithBrowseButton(FileChooserDescriptorFactory.createSingleFileNoJarsDescriptor().withTitle("The dotnet Executable"))
          .align(AlignX.FILL)
          .bindText({ options.dotnetPath ?: "" }, { options.dotnetPath = it.trim() })
          .comment("The <code>dotnet</code> that runs the inspector (.NET 8 or later). Empty: the runtime of Rider, or <code>dotnet</code> on the PATH. Now: <code>$found</code>")
      }
      row("Most bytes from the debugger:") {
        intTextField(1..Int.MAX_VALUE)
          .bindIntText({ options.maxBytes }, { options.maxBytes = it })
          .comment("Larger values are read up to this length.")
      }
      row("Bytes per evaluation:") {
        intTextField(3..Int.MAX_VALUE)
          .bindIntText({ options.chunkSize }, { options.chunkSize = it })
          .comment("The bytes read per evaluation in the debugger (as base64). Smaller chunks are used when the debugger shortens long strings.")
      }
      row("Show the objects:") {
        comboBox(ObjectsAtChoices.keys.toList(), textListCellRenderer { ObjectsAtChoices[it] ?: it })
          .bindItem({ options.showObjectsAt ?: "high" }, { options.showObjectsAt = it ?: "high" })
          .comment("When the objects pane opens by itself for new data (the Objects button still shows or hides it). Without a schema the names come from the map keys.")
      }
      group("AI Agents (MCP)") {
        row {
          checkBox("Let AI agents read from the debugger")
            .bindSelected({ options.mcpEnabled }, { options.mcpEnabled = it })
            .comment("The MCP server <code>lsmsgpack-mcp</code>, started by an agent (Claude Code, Junie, the AI Assistant...), reads the bytes of variables of the paused program through this IDE.")
        }
        row {
          checkBox("Any expression, not only variable and member paths")
            .bindSelected({ options.mcpAllowAnyExpression }, { options.mcpAllowAnyExpression = it })
            .comment("Off: agents read names and members only (<code>buffer</code>, <code>this._payload</code>, <code>items[2].Data</code>), no method calls. Getters still run, as in the Variables view.")
        }
        row {
          link("Copy the MCP server configuration...") { McpConfiguration.copy(null) }
        }
      }
    }
  }

  override fun apply() {
    super.apply()
    ExplorerSettings.getInstance().changed()
  }

  private companion object {
    val ObjectsAtChoices = linkedMapOf(
      "certain" to "Only data written from objects by LsMsgPack (an indexed schema or type ids)",
      "high" to "Also maps with the same names as keys (records of one type)",
      "medium" to "Also a single map with names as keys",
      "low" to "Any map with text keys")
  }
}
