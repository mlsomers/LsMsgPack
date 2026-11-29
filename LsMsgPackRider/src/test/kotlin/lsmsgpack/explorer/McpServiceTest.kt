package lsmsgpack.explorer

import com.google.gson.JsonObject
import com.google.gson.JsonParser
import com.intellij.testFramework.TestApplicationManager
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.BufferedReader
import java.io.InputStreamReader
import java.net.InetAddress
import java.net.Socket
import java.nio.charset.StandardCharsets
import java.nio.file.Files

/**
 * The bridge of the IDE in a headless IDE without a debug session: the lock file, the answers while nothing is debugged, the setting that
 * turns it off. Requests come from this thread, the handler asks the debugger on the EDT.
 */
class McpServiceTest {
  private fun request(port: Int, token: String, method: String, params: JsonObject = JsonObject()): JsonObject =
    Socket(InetAddress.getLoopbackAddress(), port).use { socket ->
      val body = JsonObject().apply { addProperty("token", token); addProperty("method", method); add("params", params) }
      socket.getOutputStream().write((body.toString() + "\n").toByteArray(StandardCharsets.UTF_8))
      JsonParser.parseString(BufferedReader(InputStreamReader(socket.getInputStream(), StandardCharsets.UTF_8)).readText()).asJsonObject
    }

  @Test
  fun answersWithoutADebugSessionAndStopsWhenTurnedOff() {
    TestApplicationManager.getInstance()
    val settings = ExplorerSettings.getInstance().state
    val service = McpService.getInstance()
    val dir = Files.createTempDirectory("lsmsgpack-ide-")
    try {
      settings.mcpEnabled = false
      service.sync()
      System.setProperty("LSMSGPACK_IDE_DIR", dir.toString())
      settings.mcpEnabled = true
      service.sync()
      val port = service.port
      assertNotNull("the bridge runs", port)

      val files = Files.list(dir).use { it.toList() }
      assertEquals(1, files.size)
      val lock = JsonParser.parseString(Files.readString(files[0])).asJsonObject
      assertEquals(port, lock.get("port").asInt)
      assertEquals(ProcessHandle.current().pid(), lock.get("pid").asLong)
      assertEquals(McpService.ideId, lock.get("ide").asString)
      val token = lock.get("token").asString

      val status = request(port!!, token, "status").getAsJsonObject("result")
      assertEquals(McpService.ideName, status.get("name").asString)
      assertEquals(0, status.getAsJsonArray("sessions").size())
      assertFalse("not paused: no frame", status.has("frame"))
      assertEquals("paths", status.get("expressions").asString)

      assertEquals("There is no debug session.", request(port, token, "locals").get("error").asString)
      val call = request(port, token, "read", JsonObject().apply { addProperty("expression", "GetBytes()") }).get("error").asString
      assertTrue(call, call.startsWith("Only variable and member paths"))
      val notPaused = request(port, token, "read", JsonObject().apply { addProperty("expression", "data") }).get("error").asString
      assertTrue(notPaused, notPaused.contains("not paused"))

      // Any expression: the setting is read with each request
      settings.mcpAllowAnyExpression = true
      assertEquals("any", request(port, token, "status").getAsJsonObject("result").get("expressions").asString)
      assertTrue(request(port, token, "read", JsonObject().apply { addProperty("expression", "GetBytes()") }).get("error").asString.contains("not paused"))

      settings.mcpEnabled = false
      ExplorerSettings.getInstance().changed()
      assertNull(service.port)
      assertEquals(0L, Files.list(dir).use { it.count() })
    } finally {
      // Stopped, so no lock file of the test lands in ~/.lsmsgpack/ide; the defaults back for the other tests
      settings.mcpEnabled = false
      service.sync()
      System.clearProperty("LSMSGPACK_IDE_DIR")
      dir.toFile().deleteRecursively()
      settings.mcpEnabled = true
      settings.mcpAllowAnyExpression = false
    }
  }
}
