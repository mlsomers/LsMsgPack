package lsmsgpack.explorer

import com.intellij.ide.BrowserUtil
import com.intellij.ide.plugins.PluginManagerCore
import com.intellij.openapi.application.ApplicationInfo
import com.intellij.openapi.application.ApplicationManager
import com.intellij.openapi.application.ModalityState
import com.intellij.openapi.extensions.PluginId
import com.intellij.openapi.project.Project
import com.intellij.openapi.ui.DialogWrapper
import com.intellij.ui.components.ActionLink
import com.intellij.ui.components.JBLabel
import com.intellij.util.IconUtil
import com.intellij.util.ui.JBUI
import java.awt.BorderLayout
import java.awt.Font
import java.util.concurrent.ExecutionException
import java.util.concurrent.TimeUnit
import javax.swing.Action
import javax.swing.Box
import javax.swing.BoxLayout
import javax.swing.JComponent
import javax.swing.JPanel

/**
 * Versions, license and links, as the About of the other explorers (the cross-platform explorer's AboutDialog, the VS Code extension's about).
 */
class AboutDialog(project: Project?) : DialogWrapper(project) {
  private val inspector = JBLabel("Inspector (LsMsgPack): ...")

  init {
    title = "About MsgPack Explorer"
    init()
    // The backend's version (starting it can take a moment, or fail without a .NET runtime)
    ApplicationManager.getApplication().executeOnPooledThread {
      val text = try {
        InspectorService.getInstance().client().version().get(30, TimeUnit.SECONDS)
      } catch (e: Exception) {
        "not available (${(if (e is ExecutionException) e.cause else e)?.message ?: e})"
      }
      ApplicationManager.getApplication().invokeLater({ inspector.text = "Inspector (LsMsgPack): $text" }, ModalityState.any())
    }
  }

  override fun createCenterPanel(): JComponent {
    val version = pluginVersion()
    val text = JPanel()
    text.layout = BoxLayout(text, BoxLayout.Y_AXIS)
    val name = JBLabel("MsgPack Explorer")
    name.font = name.font.deriveFont(Font.BOLD, name.font.size2D * 1.5f)
    text.add(name)
    text.add(JBLabel("Version $version"))
    text.add(gap())
    text.add(JBLabel("Explorer and debugger for MsgPack formatted data."))
    // The plugin's version is the date of the release (CommonAssemblyInfo.cs): its year ends the copyright
    text.add(JBLabel("Copyright © Matheu Louis Somers 2015-${version.substringBefore('.')}, Apache License 2.0."))
    text.add(gap())
    for (detail in listOf(inspector, JBLabel("${ApplicationInfo.getInstance().fullApplicationName} (${ApplicationInfo.getInstance().build.asString()})"))) {
      detail.foreground = Palette.Caption
      detail.setCopyable(true)
      text.add(detail)
    }
    text.add(gap())
    val links = JPanel()
    links.layout = BoxLayout(links, BoxLayout.X_AXIS)
    for ((caption, url) in listOf("Open on GitHub" to GitHubUrl, "Buy me a coffee" to CoffeeUrl, "Donate via PayPal" to PayPalUrl)) {
      val link = ActionLink(caption) { BrowserUtil.browse(url) }
      link.toolTipText = url
      if (links.componentCount > 0)
        links.add(JBLabel("   "))
      links.add(link)
    }
    links.alignmentX = JComponent.LEFT_ALIGNMENT
    text.add(links)

    val panel = JPanel(BorderLayout(JBUI.scale(16), 0))
    val logo = JBLabel(IconUtil.scale(ExplorerIcons.Plugin, null, 64f / 40f))
    logo.verticalAlignment = JBLabel.TOP
    panel.add(logo, BorderLayout.WEST)
    panel.add(text, BorderLayout.CENTER)
    return panel
  }

  override fun createActions(): Array<Action> = arrayOf(okAction)

  private fun gap(): JComponent = Box.createVerticalStrut(JBUI.scale(8)) as JComponent

  companion object {
    const val PluginIdText = "com.github.mlsomers.lsmsgpack-explorer"
    const val GitHubUrl = "https://github.com/mlsomers/LsMsgPack"
    const val DocumentationUrl = "https://github.com/mlsomers/LsMsgPack/blob/master/LsMsgPackRider/README.md"
    private const val CoffeeUrl = "https://www.buymeacoffee.com/mlsomers"
    private const val PayPalUrl = "https://www.paypal.com/donate/?business=BMSG85VAYSCUC&no_recurring=0&currency_code=EUR"

    fun pluginVersion(): String = PluginManagerCore.getPlugin(PluginId.getId(PluginIdText))?.version ?: "unknown"
  }
}
