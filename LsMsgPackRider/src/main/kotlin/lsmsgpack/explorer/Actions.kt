package lsmsgpack.explorer

import com.intellij.openapi.actionSystem.ActionUpdateThread
import com.intellij.openapi.actionSystem.AnActionEvent
import com.intellij.openapi.actionSystem.CommonDataKeys
import com.intellij.openapi.project.DumbAwareAction

/** Tools | MsgPack Explorer | Open File... */
class OpenFileAction : DumbAwareAction() {
  override fun actionPerformed(e: AnActionEvent) {
    Explorer.chooseFile(e.project ?: return)
  }

  override fun update(e: AnActionEvent) {
    e.presentation.isEnabledAndVisible = e.project != null
  }

  override fun getActionUpdateThread(): ActionUpdateThread = ActionUpdateThread.BGT
}

/** Tools | MsgPack Explorer | Explore Bytes from Clipboard */
class FromClipboardAction : DumbAwareAction() {
  override fun actionPerformed(e: AnActionEvent) {
    Explorer.fromClipboard(e.project ?: return)
  }

  override fun update(e: AnActionEvent) {
    e.presentation.isEnabledAndVisible = e.project != null
  }

  override fun getActionUpdateThread(): ActionUpdateThread = ActionUpdateThread.BGT
}

/** Open in MsgPack Explorer: the context menus of the project view, Rider's Solution Explorer and editor tabs. */
class ExploreFileAction : DumbAwareAction() {
  override fun actionPerformed(e: AnActionEvent) {
    val project = e.project ?: return
    val file = e.getData(CommonDataKeys.VIRTUAL_FILE) ?: return
    Explorer.open(project, file)
  }

  override fun update(e: AnActionEvent) {
    val file = e.getData(CommonDataKeys.VIRTUAL_FILE)
    e.presentation.isEnabledAndVisible = e.project != null && file != null && !file.isDirectory
  }

  override fun getActionUpdateThread(): ActionUpdateThread = ActionUpdateThread.BGT
}

/** Explore Selected Text as MsgPack: the editor's context menu, when text is selected (a hex dump in a log, a base64 string in a test...). */
class FromSelectionAction : DumbAwareAction() {
  override fun actionPerformed(e: AnActionEvent) {
    val project = e.project ?: return
    val text = e.getData(CommonDataKeys.EDITOR)?.selectionModel?.selectedText ?: return
    Explorer.fromText(project, "Selection", text)
  }

  override fun update(e: AnActionEvent) {
    val editor = e.getData(CommonDataKeys.EDITOR)
    e.presentation.isEnabledAndVisible = e.project != null && editor != null && editor.selectionModel.hasSelection()
  }

  override fun getActionUpdateThread(): ActionUpdateThread = ActionUpdateThread.BGT
}
