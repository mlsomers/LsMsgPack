package lsmsgpack.explorer

import com.intellij.icons.AllIcons
import com.intellij.openapi.application.ApplicationManager
import com.intellij.openapi.fileChooser.FileChooser
import com.intellij.openapi.fileChooser.FileChooserDescriptorFactory
import com.intellij.openapi.fileEditor.FileEditor
import com.intellij.openapi.fileEditor.FileEditorManager
import com.intellij.openapi.fileEditor.FileEditorPolicy
import com.intellij.openapi.fileEditor.FileEditorProvider
import com.intellij.openapi.fileEditor.FileEditorState
import com.intellij.openapi.fileEditor.OpenFileDescriptor
import com.intellij.openapi.fileTypes.FileType
import com.intellij.openapi.ide.CopyPasteManager
import com.intellij.openapi.project.DumbAware
import com.intellij.openapi.project.Project
import com.intellij.openapi.ui.Messages
import com.intellij.openapi.util.Disposer
import com.intellij.openapi.util.Key
import com.intellij.openapi.util.UserDataHolderBase
import com.intellij.openapi.vfs.LocalFileSystem
import com.intellij.openapi.vfs.VirtualFile
import java.awt.datatransfer.DataFlavor
import java.beans.PropertyChangeListener
import java.io.File
import java.util.concurrent.ExecutionException
import javax.swing.Icon
import javax.swing.JComponent

/**
 * Opens data in the explorer: files (in an editor tab, any extension), bytes (from the clipboard or the debugger, as a file in memory) and text holding bytes.
 */
object Explorer {
  /** Set on a file of another type that was opened in the explorer (removed when its explorer closes). */
  val ExploreAsMsgPack: Key<Boolean> = Key.create("lsmsgpack.exploreAsMsgPack")

  /** Shows a file in the explorer, whatever its type. */
  fun open(project: Project, file: VirtualFile) {
    val editors = FileEditorManager.getInstance(project)
    if (!MsgPackEditorProvider.isMsgPack(file)) {
      file.putUserData(ExploreAsMsgPack, true)
      // Open in another editor: the explorer is only offered for a file that is opened again
      if (editors.isFileOpen(file) && editors.getEditors(file).none { it is MsgPackFileEditor })
        editors.closeFile(file)
    }
    OpenFileDescriptor(project, file).navigate(true)
  }

  /** Shows bytes in the tool window (the clipboard's, a selection's). */
  fun openBytes(project: Project, name: String, bytes: ByteArray) {
    ExplorerToolWindow.showBytes(project, name, bytes)
  }

  /** Asks for a file and shows it. */
  fun chooseFile(project: Project) {
    val descriptor = FileChooserDescriptorFactory.createSingleFileNoJarsDescriptor().withTitle("Open in MsgPack Explorer")
    FileChooser.chooseFile(descriptor, project, null) { open(project, it) }
  }

  /**
   * The bytes on the clipboard: a copied file (a file manager also puts its path on the clipboard as text), or text as hex, base64, delimited values...
   */
  fun fromClipboard(project: Project) {
    val clipboard = CopyPasteManager.getInstance()
    if (clipboard.areDataFlavorsAvailable(DataFlavor.javaFileListFlavor)) {
      val files = clipboard.getContents<List<File>>(DataFlavor.javaFileListFlavor)
      val copied = files?.firstOrNull { it.isFile }
      if (copied != null) {
        val file = LocalFileSystem.getInstance().refreshAndFindFileByIoFile(copied)
        if (file != null) {
          open(project, file)
          return
        }
      }
    }
    val text = clipboard.getContents<String>(DataFlavor.stringFlavor)
    if (text.isNullOrBlank()) {
      Messages.showInfoMessage(project, "The clipboard has no bytes: copy them as hex or base64 (or copy a file).", "MsgPack Explorer")
      return
    }
    // A copied path (a file manager's text, or copied from the terminal)
    val trimmed = text.trim()
    if (!trimmed.contains('\n') && trimmed.length < 1024) {
      val local = try {
        File(trimmed.removePrefix("file://"))
      } catch (_: Exception) {
        null
      }
      if (local != null && local.isAbsolute && local.isFile) {
        LocalFileSystem.getInstance().refreshAndFindFileByIoFile(local)?.let {
          open(project, it)
          return
        }
      }
    }
    fromText(project, "Clipboard", text)
  }

  /** Text holding bytes (hex, base64, delimited values, b'...'), read by the inspector (LsMsgPack.Inspector's ByteText, as in the other explorers). */
  fun fromText(project: Project, name: String, text: String) {
    ApplicationManager.getApplication().executeOnPooledThread {
      try {
        val bytes = InspectorService.getInstance().client().parse(text).get()
        ApplicationManager.getApplication().invokeLater {
          if (!project.isDisposed)
            openBytes(project, name, bytes)
        }
      } catch (e: Exception) {
        val message = (if (e is ExecutionException) e.cause else e)?.message ?: e.toString()
        ApplicationManager.getApplication().invokeLater {
          Messages.showErrorDialog(project, "The text does not hold bytes the explorer can read.\n$message", "MsgPack Explorer")
        }
      }
    }
  }

  /** The bytes as hex in pairs separated by spaces ("81 A5 6D ..."), as the other explorers copy them (and read them back). */
  fun toHex(bytes: ByteArray): String {
    if (bytes.isEmpty())
      return ""
    val digits = "0123456789ABCDEF"
    val chars = CharArray(bytes.size * 3 - 1) { ' ' }
    for (t in bytes.indices) {
      val b = bytes[t].toInt() and 0xff
      chars[t * 3] = digits[b shr 4]
      chars[t * 3 + 1] = digits[b and 0xf]
    }
    return String(chars)
  }
}

/** .msgpack and .mpk files (the VS Code extension's selector). */
object MsgPackFileType : FileType {
  override fun getName(): String = "MsgPack"
  override fun getDescription(): String = "MsgPack data"
  override fun getDefaultExtension(): String = "msgpack"
  override fun getIcon(): Icon = AllIcons.FileTypes.BinaryData
  override fun isBinary(): Boolean = true
  override fun isReadOnly(): Boolean = false
  override fun getCharset(file: VirtualFile, content: ByteArray): String? = null
}

/** The explorer as the editor of MsgPack files, and of files opened in it with Open in MsgPack Explorer. */
class MsgPackEditorProvider : FileEditorProvider, DumbAware {
  override fun accept(project: Project, file: VirtualFile): Boolean = !file.isDirectory && (isMsgPack(file) || file.getUserData(Explorer.ExploreAsMsgPack) == true)

  override fun acceptRequiresReadAction(): Boolean = false

  override fun createEditor(project: Project, file: VirtualFile): FileEditor = MsgPackFileEditor(project, file)

  override fun getEditorTypeId(): String = "lsmsgpack-explorer"

  override fun getPolicy(): FileEditorPolicy = FileEditorPolicy.HIDE_DEFAULT_EDITOR

  companion object {
    fun isMsgPack(file: VirtualFile): Boolean = file.fileType == MsgPackFileType
  }
}

class MsgPackFileEditor(project: Project, private val file: VirtualFile) : UserDataHolderBase(), FileEditor {
  private val panel = ExplorerPanel(project, file)

  init {
    Disposer.register(this, panel)
  }

  override fun getComponent(): JComponent = panel
  override fun getPreferredFocusedComponent(): JComponent = panel.preferredFocus
  override fun getName(): String = "MsgPack Explorer"
  override fun setState(state: FileEditorState) {}
  override fun isModified(): Boolean = false
  override fun isValid(): Boolean = file.isValid
  override fun addPropertyChangeListener(listener: PropertyChangeListener) {}
  override fun removePropertyChangeListener(listener: PropertyChangeListener) {}
  override fun getFile(): VirtualFile = file

  override fun dispose() {
    // A file of another type opens in its own editor again
    file.putUserData(Explorer.ExploreAsMsgPack, null)
  }
}
