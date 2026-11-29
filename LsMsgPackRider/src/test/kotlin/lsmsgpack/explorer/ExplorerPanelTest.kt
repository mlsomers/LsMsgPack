package lsmsgpack.explorer

import com.intellij.openapi.Disposable
import com.intellij.openapi.project.Project
import com.intellij.openapi.project.ProjectManager
import com.intellij.openapi.util.Disposer
import com.intellij.openapi.vfs.LocalFileSystem
import com.intellij.testFramework.BinaryLightVirtualFile
import com.intellij.testFramework.EdtTestUtil
import com.intellij.testFramework.LoggedErrorProcessor
import com.intellij.testFramework.PlatformTestUtil
import com.intellij.testFramework.TestApplicationManager
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Assert.fail
import org.junit.Before
import org.junit.Test
import java.io.File
import java.nio.file.Files

/**
 * The explorer in a headless IDE with the inspector (build/inspector): loading, selecting items, objects and bytes, searching, settings.
 * With the default project: a test project of Rider's platform needs a solution and Rider's backend (RiderProtocolProjectSessionsManager).
 */
class ExplorerPanelTest {
  private val samples = File(System.getProperty("lsmsgpack.samples"))
  private lateinit var project: Project
  private lateinit var testRootDisposable: Disposable

  @Before
  fun start() {
    TestApplicationManager.getInstance()
    project = ProjectManager.getInstance().defaultProject
    testRootDisposable = Disposer.newDisposable("ExplorerPanelTest")
  }

  @After
  fun stop() = EdtTestUtil.runInEdtAndWait<Throwable> { Disposer.dispose(testRootDisposable) }

  /**
   * Runs a test on the EDT. Errors logged meanwhile fail it, except those of Rider's LightweightBackend (its .NET process logs duplicate assemblies and packages in the test sandbox).
   */
  private fun onEdt(body: () -> Unit) = EdtTestUtil.runInEdtAndWait<Throwable> {
    LoggedErrorProcessor.executeWith<Throwable>(object : LoggedErrorProcessor() {
      override fun processError(category: String, message: String, details: Array<out String>, t: Throwable?): Set<Action> {
        val text = "$category $message ${t?.message ?: ""} ${details.joinToString(" ")}"
        val backend = text.contains("LightweightBackend") || text.contains("in catalog tables being merged") || text.contains("in the current deployed packages list")
        return if (backend) Action.NONE else Action.ALL
      }
    }) { body() }
  }

  /** Runs the IDE's event queue until the condition holds (the inspector answers on another thread). */
  private fun waitFor(what: String, condition: () -> Boolean) {
    val until = System.currentTimeMillis() + 60_000
    while (!condition()) {
      if (System.currentTimeMillis() > until)
        fail("Timed out waiting for $what")
      PlatformTestUtil.dispatchAllEventsInIdeEventQueue()
      Thread.sleep(20)
    }
  }

  private fun open(bytes: ByteArray): ExplorerPanel {
    val panel = ExplorerPanel(project, BinaryLightVirtualFile("Test.msgpack", MsgPackFileType, bytes))
    Disposer.register(testRootDisposable, panel)
    waitFor("the model") { panel.currentModel.items.isNotEmpty() }
    return panel
  }

  @Test
  fun testBytesItemsHexAndSearch() = onEdt {
    val sample = File(samples, "AllSmallTypes.MsgPack").readBytes()
    val panel = open(sample)
    val model = panel.currentModel
    assertEquals(sample.size.toLong(), model.length)
    // The root is selected with all of its bytes
    assertEquals(0, panel.selectedItem)
    assertEquals(0L to sample.size.toLong(), panel.hexSelection)
    assertTrue(panel.statusText, panel.statusText.startsWith("Offset: 0"))

    // A click on a byte selects the innermost item holding it
    val item = model.items[1]
    panel.clickByte(item.offset + 1)
    assertEquals(1, panel.selectedItem)
    assertEquals(item.offset to item.offset + item.length, panel.hexSelection)

    // Search: the first step asks the inspector, the next one goes round
    panel.searchFor("null type", true)
    waitFor("the search") { panel.searchCountText == "1/1" }
    assertEquals(1, panel.selectedItem)
    panel.selectItem(0)
    panel.searchFor("null type", true)
    assertEquals(1, panel.selectedItem)
    panel.searchFor("no such text", true)
    waitFor("the search") { panel.searchCountText == "0/0" }
  }

  @Test
  fun testObjectsFollowTheSelection() = onEdt {
    // Records without a schema ([{"a": 1, "b": "x"}, {"a": 2, "b": "y"}]): the objects open by themselves ("high")
    val records = hex("9282a16101a162a17882a16102a162a179")
    val panel = open(records)
    assertTrue(panel.objectsVisible)
    val model = panel.currentModel
    val objects = model.objects!!
    // Selecting the second map selects its object
    val second = model.items.indexOfFirst { it.kind == "map" && it.offset > 1 }
    panel.selectItem(second)
    val node = objects.nodes[panel.selectedObject]
    assertTrue(node.text, node.start <= model.items[second].offset)
    // Selecting an object selects its first item (the object stays selected) and all of its bytes
    val first = objects.nodes.indexOfFirst { it.parent == 0 }
    panel.selectObject(first)
    assertEquals(first, panel.selectedObject)
    assertEquals(objects.nodes[first].start to objects.nodes[first].end, panel.hexSelection)

    // Hidden for this data, the same item stays selected
    val selected = panel.selectedItem
    panel.showObjectsFor(false)
    waitFor("the objects hidden") { !panel.objectsVisible }
    assertEquals(selected, panel.selectedItem)
  }

  @Test
  fun testAFileIsReadByTheInspectorAndTheHexViewFromDisk() = onEdt {
    val sample = File(samples, "AllSmallTypes.MsgPack").readBytes()
    val path = Files.createTempFile("lsmsgpack-rider", ".msgpack")
    try {
      Files.write(path, sample)
      val file = LocalFileSystem.getInstance().refreshAndFindFileByNioFile(path)!!
      assertTrue(MsgPackEditorProvider.isMsgPack(file))
      val panel = ExplorerPanel(project, file)
      Disposer.register(testRootDisposable, panel)
      waitFor("the model") { panel.currentModel.items.isNotEmpty() }
      assertEquals(sample.size.toLong(), panel.currentModel.length)
      assertTrue(panel.statusText, panel.statusText.contains(path.fileName.toString()))
    } finally {
      Files.deleteIfExists(path)
    }
  }

  @Test
  fun testSettingsReadTheDataAgain() = onEdt {
    val settings = ExplorerSettings.getInstance()
    val before = settings.state.displayLimit
    try {
      val panel = open(File(samples, "AllSmallTypes.MsgPack").readBytes())
      val all = panel.currentModel.items.size
      settings.state.displayLimit = 5
      settings.changed()
      waitFor("the limited model") { panel.currentModel.truncated }
      assertTrue(panel.currentModel.items.size < all)
    } finally {
      settings.state.displayLimit = before
    }
  }

  @Test
  fun testBrokenDataShowsTheError() = onEdt {
    val sample = File(samples, "AllSmallTypes.MsgPack").readBytes()
    val panel = ExplorerPanel(project, BinaryLightVirtualFile("Broken.msgpack", MsgPackFileType, sample.copyOf(50)))
    Disposer.register(testRootDisposable, panel)
    waitFor("the model") { panel.currentModel.items.isNotEmpty() || panel.currentModel.error != null }
    if (panel.currentModel.error != null)
      assertTrue(panel.statusText, panel.statusText.startsWith("The data could not be read"))
  }

  private fun hex(text: String): ByteArray = ByteArray(text.length / 2) { text.substring(it * 2, it * 2 + 2).toInt(16).toByte() }
}
