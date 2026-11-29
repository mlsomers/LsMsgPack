package lsmsgpack.explorer

import org.junit.After
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Assert.fail
import org.junit.Test
import java.io.File
import java.nio.file.Files
import java.util.concurrent.ExecutionException
import java.util.concurrent.TimeUnit

/**
 * The client with the inspector (build/inspector, published by the build before the tests): as the VS Code extension's test/inspectorClient.test.js,
 * plus what only this client asks (parse, the model without the hex bytes).
 */
class InspectorClientTest {
  private val assembly = System.getProperty("lsmsgpack.inspector")
  private val samples = File(System.getProperty("lsmsgpack.samples"))
  private val sample = File(samples, "AllSmallTypes.MsgPack").readBytes()
  private val client = InspectorClient(System.getenv("DOTNET") ?: "dotnet", assembly)
  private val settings = LoadSettings()

  @After
  fun stop() = client.close()

  private fun <T> wait(future: java.util.concurrent.CompletableFuture<T>): T = future.get(60, TimeUnit.SECONDS)

  @Test
  fun loadSearchSettingsAndErrors() {
    assertTrue(wait(client.version()).matches(Regex("""\d+\.\d+.*""")))

    val model = wait(client.load("a", sample, settings))
    assertEquals(sample.size.toLong(), model.length)
    val root = model.items[0]
    assertEquals("array", root.kind)
    assertEquals(0L, root.offset)
    assertEquals(sample.size.toLong(), root.length)
    assertEquals(1, root.typeBytes)
    assertEquals(2, root.lengthBytes) // array 16
    assertEquals("String (fixstr) with the value \"Null type:\"", model.items[1].text)
    assertTrue(model.items[1].props.any { it.name == "Offset" && it.value == "3" })
    assertEquals(false, model.hasSchema)
    assertEquals("Low", model.objectConfidence) // a map with text keys
    assertNull(model.objects) // auto: below "high"
    assertTrue(model.issues.any { it.severity == "Warning" && it.bytes == 1 })
    assertTrue(model.skipped.isEmpty())

    val found = wait(client.search("a", "null type", false))
    assertEquals(listOf(1), found.displayed)
    assertEquals(1, found.total)
    assertEquals(0, wait(client.search("a", "null type", true)).total)

    // Again without the data, with other settings
    val limited = wait(client.load("a", null, settings.copy(displayLimit = 5, objects = "show")))
    assertTrue(limited.truncated)
    assertTrue(limited.items.size < model.items.size)
    assertTrue(limited.objects!!.nodes.isNotEmpty())
    assertEquals(limited.items.size, limited.objects!!.itemObjects.size)

    // Cut off: an error without "keep processing", items after it with it
    val broken = wait(client.load("b", sample.copyOf(50), settings))
    assertTrue(broken.error != null || broken.issues.isNotEmpty())
    val kept = wait(client.load("b", null, settings.copy(continueOnError = true)))
    assertNull(kept.error)
    assertTrue(kept.items.size > 1)

    // Forgotten: "load" without data fails, the explorer then sends the data again
    wait(client.close("a"))
    try {
      wait(client.load("a", null, settings))
      fail("an unknown document")
    } catch (e: ExecutionException) {
      assertTrue(e.cause is InspectorException)
      assertTrue(e.cause!!.message!!.startsWith("Unknown document"))
    }
  }

  @Test
  fun fileWithoutTheHexBytes() {
    val file = Files.createTempFile("lsmsgpack-rider", ".msgpack")
    try {
      // A bin larger than the value limit of 16 MiB: only its ends are kept, the middle is a skipped part the explorer reads from the file itself
      val content = ByteArray(17 * 1024 * 1024) { (it % 251).toByte() }
      val bin = ByteArray(5 + content.size)
      bin[0] = 0xc6.toByte() // bin 32
      bin[1] = (content.size ushr 24).toByte()
      bin[2] = (content.size ushr 16).toByte()
      bin[3] = (content.size ushr 8).toByte()
      bin[4] = content.size.toByte()
      System.arraycopy(content, 0, bin, 5, content.size)
      Files.write(file, bin)
      val model = wait(client.loadFile("f", file.toString(), settings))
      assertEquals(bin.size.toLong(), model.length)
      assertEquals(1, model.skipped.size)
      assertTrue(model.items[0].truncated)
      // The rows of the hex view, from the file: the bytes around the skipped part are where the layout says
      val kept = model.length - model.skipped.sumOf { it.length }
      val layout = HexLayout(kept.toInt(), model.skipped)
      FileByteSource(file).use { source ->
        val buffer = ByteArray(16)
        val after = layout.rowOfSkipped(0) + 1
        val row = layout.row(after)
        val offset = layout.toOffset(row.start)
        assertEquals(model.skipped[0].offset + model.skipped[0].length, offset)
        assertEquals(row.count, source.read(offset, buffer, row.count))
        assertEquals(bin[offset.toInt()], buffer[0])
      }
    } finally {
      Files.deleteIfExists(file)
    }
  }

  @Test
  fun parseTextLikeTheOtherExplorers() {
    assertArrayEquals(byteArrayOf(0x81.toByte(), 0xa1.toByte(), 0x61, 0x01), wait(client.parse("81 A1 61 01")))
    assertArrayEquals(byteArrayOf(0x81.toByte(), 0xa1.toByte(), 0x61, 0x01), wait(client.parse("gaFhAQ==")))
    assertArrayEquals(byteArrayOf(0x81.toByte(), 0xa1.toByte(), 0x61, 0x01), wait(client.parse("0x81, 0xA1, 0x61, 0x01")))
    try {
      wait(client.parse("not bytes!"))
      fail("not bytes")
    } catch (e: ExecutionException) {
      assertTrue(e.cause is InspectorException)
    }
    assertEquals("81 A1 61 01", Explorer.toHex(byteArrayOf(0x81.toByte(), 0xa1.toByte(), 0x61, 0x01)))
    assertEquals("", Explorer.toHex(ByteArray(0)))
  }

  @Test
  fun startedAgainAfterItStopped() {
    wait(client.version())
    val first = client.generation
    assertNotEquals(0, first)
    client.close()
    assertEquals(0, client.generation)
    wait(client.version())
    assertNotEquals(first, client.generation)
  }

  @Test
  fun aMissingRuntimeSaysWhatIsNeeded() {
    InspectorClient("/nonexistent/dotnet", assembly).use { missing ->
      try {
        wait(missing.version())
        fail("no runtime")
      } catch (e: ExecutionException) {
        assertTrue(e.cause!!.message!!.contains(".NET runtime"))
      }
    }
  }
}
