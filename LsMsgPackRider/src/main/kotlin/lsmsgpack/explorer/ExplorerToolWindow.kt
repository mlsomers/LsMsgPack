package lsmsgpack.explorer

import com.intellij.openapi.project.DumbAware
import com.intellij.openapi.project.Project
import com.intellij.openapi.vfs.VirtualFile
import com.intellij.openapi.wm.ToolWindow
import com.intellij.openapi.wm.ToolWindowFactory
import com.intellij.openapi.wm.ToolWindowManager
import com.intellij.openapi.wm.ex.ToolWindowEx
import com.intellij.testFramework.BinaryLightVirtualFile
import com.intellij.ui.content.ContentFactory

/**
 * The explorer as a tool window (docked at a side or the bottom, or floating; an editor can only be in the editor area): a tab per payload.
 * Bytes from the debugger, the clipboard and selected text open here, files in an editor (the toolbar moves them between the two).
 */
class ExplorerToolWindowFactory : ToolWindowFactory, DumbAware {
  override fun createToolWindowContent(project: Project, toolWindow: ToolWindow) {
    (toolWindow as? ToolWindowEx)?.emptyText?.text = "View a variable as MsgPack in the debugger, or explore bytes from the clipboard"
  }

  override fun shouldBeAvailable(project: Project): Boolean = true
}

object ExplorerToolWindow {
  const val Id = "MsgPack Explorer"

  /** Shows bytes in a new tab, with a warning above them (e.g. only the first bytes were read). */
  fun showBytes(project: Project, title: String, bytes: ByteArray, warning: String? = null) {
    val file = BinaryLightVirtualFile(fileName(title), MsgPackFileType, bytes)
    file.isWritable = false
    show(project, title, file, warning)
  }

  /** Shows a file (or bytes in memory) in a new tab. */
  fun show(project: Project, title: String, file: VirtualFile, warning: String? = null) {
    val window = ToolWindowManager.getInstance(project).getToolWindow(Id) ?: return
    val panel = ExplorerPanel(project, file, warning, inToolWindow = true)
    val content = ContentFactory.getInstance().createContent(panel, title, false)
    content.isCloseable = true
    content.setDisposer(panel)
    content.preferredFocusableComponent = panel.preferredFocus
    content.description = file.presentableUrl
    window.contentManager.addContent(content)
    window.contentManager.setSelectedContent(content, true)
    window.activate(null)
  }

  /** A file name for bytes (Save As proposes it): the expression without what a file name cannot hold. */
  private fun fileName(title: String): String {
    val name = title.substringBefore(" (").replace(Regex("""[^\w.\-]+"""), "_").trim('_').take(60)
    return (if (name.isEmpty()) "data" else name) + ".msgpack"
  }
}
