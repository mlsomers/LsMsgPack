package lsmsgpack.explorer

import com.google.gson.JsonObject
import com.google.gson.JsonParser
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Assert.fail
import org.junit.Test
import java.io.BufferedReader
import java.io.File
import java.io.InputStreamReader
import java.net.InetAddress
import java.net.Socket
import java.nio.charset.StandardCharsets
import java.nio.file.Files
import java.nio.file.attribute.PosixFilePermissions
import java.util.Base64
import java.util.concurrent.TimeUnit

/**
 * The bridge between the MCP server and the debugger with a fake debugger, as the VS Code extension's test/mcpBridge.test.js. The last test runs
 * the MCP server (build/mcp, published by the build before the tests) against the bridge, the way an agent's MCP server reaches the IDE.
 */
class McpBridgeTest {
  private val sample = File(System.getProperty("lsmsgpack.samples"), "AllSmallTypes.MsgPack").readBytes()

  @Test
  fun dotnetToolOnThePathInTheFolderOfGlobalToolsOrNotInstalled() {
    val files = HashSet<String>()
    val exists = { file: String -> file in files }
    assertNull(BridgeServer.findMcpTool(mapOf("PATH" to "/usr/bin:/opt/tools", "HOME" to "/home/me"), false, exists))
    files.add("/home/me/.dotnet/tools/lsmsgpack-mcp")
    assertEquals("/home/me/.dotnet/tools/lsmsgpack-mcp", BridgeServer.findMcpTool(mapOf("PATH" to "/usr/bin", "HOME" to "/home/me"), false, exists))
    files.add("/opt/tools/lsmsgpack-mcp")
    assertEquals("lsmsgpack-mcp", BridgeServer.findMcpTool(mapOf("PATH" to "/usr/bin:/opt/tools", "HOME" to "/home/me"), false, exists))
    files.add("C:\\Users\\me\\.dotnet\\tools\\lsmsgpack-mcp.exe")
    assertEquals("C:\\Users\\me\\.dotnet\\tools\\lsmsgpack-mcp.exe", BridgeServer.findMcpTool(mapOf("Path" to "C:\\Windows", "USERPROFILE" to "C:\\Users\\me"), true, exists))
  }

  @Test
  fun onlyVariableAndMemberPaths() {
    for (ok in listOf("buffer", "this._payload", "response.Content", "items[2].Data", "map[\"key\"]", "d['k']", "a?.b", "x!.y", "a?[0]", "value!", "@class", "\$scope.data", " spaced . path "))
      assertTrue(ok, BridgeServer.isSimplePath(ok))
    for (bad in listOf("GetBytes()", "a.b()", "x = 1", "a + b", "list[i]", "new byte[3]", "File.Delete(\"x\")", "a;b", "", "a[1](2)", "\"text\"", "map[\"a\\\"b\"]"))
      assertFalse(bad, BridgeServer.isSimplePath(bad))
  }

  @Test
  fun schemaExpression() {
    assertEquals("((LsMsgPack.SchemaStore)(_options.SchemaStore)).GetSchema(LsMsgPack.SchemaId.Parse(\"0123456789abcdef0123456789abcdef\"))",
      BridgeServer.schemaExpression("_options.SchemaStore", "0123456789abcdef0123456789abcdef"))
    try {
      BridgeServer.schemaExpression("s", "\"); System.IO.File.Delete(\"x")
      fail("not a schema id")
    } catch (e: IllegalArgumentException) {
      assertTrue(e.message!!.contains("Not a schema id"))
    }
  }

  @Test
  fun configurationForTheAgents() {
    val choices = McpConfiguration.choices(listOf("/opt/dotnet", "/home/me/My Plugins/mcp/LsMsgPackMcp.dll"), windows = false)
    assertEquals("claude mcp add lsmsgpack -- /opt/dotnet '/home/me/My Plugins/mcp/LsMsgPackMcp.dll'", choices[0].text)
    val json = JsonParser.parseString(choices[1].text).asJsonObject.getAsJsonObject("mcpServers").getAsJsonObject("lsmsgpack")
    assertEquals("/opt/dotnet", json.get("command").asString)
    assertEquals("/home/me/My Plugins/mcp/LsMsgPackMcp.dll", json.getAsJsonArray("args")[0].asString)
    assertEquals("stdio", JsonParser.parseString(choices[2].text).asJsonObject.getAsJsonObject("servers").getAsJsonObject("lsmsgpack").get("type").asString)
    // The .NET tool: no arguments
    val tool = McpConfiguration.choices(listOf("lsmsgpack-mcp"), windows = false)
    assertEquals("claude mcp add lsmsgpack -- lsmsgpack-mcp", tool[0].text)
    assertFalse(JsonParser.parseString(tool[1].text).asJsonObject.getAsJsonObject("mcpServers").getAsJsonObject("lsmsgpack").has("args"))
    assertEquals("'it'\"'\"'s'", McpConfiguration.quote("it's", false))
    assertEquals("\"C:\\Program Files\\dotnet\\dotnet.exe\"", McpConfiguration.quote("C:\\Program Files\\dotnet\\dotnet.exe", true))
  }

  private class FakeHandler(private val sample: ByteArray) : BridgeHandler {
    val reads = ArrayList<ReadRequest>()

    override fun status() = StatusResult("rider", "Fake", listOf("/w"), listOf(SessionInfo("1", "Launch", ".NET Project", true)),
      FrameInfo("Main", "/w/Program.cs", 7, "Launch"), "paths")

    override fun locals(maxVariables: Int) = LocalsResult(FrameInfo("Main"), listOf(VariableInfo("Locals", "data", "byte[]", "{byte[400]}", "data")), false)

    override fun read(request: ReadRequest): ReadResponse {
      synchronized(reads) { reads.add(request) }
      if (request.expression != "data")
        throw DebugException("error CS0103: The name '${request.expression}' does not exist")
      return ReadResponse(Base64.getEncoder().encodeToString(sample), "byte[]", sample.size, "Launch")
    }
  }

  private fun request(port: Int, body: JsonObject): JsonObject = Socket(InetAddress.getLoopbackAddress(), port).use { socket ->
    socket.getOutputStream().write((body.toString() + "\n").toByteArray(StandardCharsets.UTF_8))
    JsonParser.parseString(BufferedReader(InputStreamReader(socket.getInputStream(), StandardCharsets.UTF_8)).readText()).asJsonObject
  }

  private fun body(token: String, method: String, params: JsonObject? = null) = JsonObject().apply {
    addProperty("token", token)
    addProperty("method", method)
    if (params != null)
      add("params", params)
  }

  @Test
  fun requestsOverTcpTokenLockFile() {
    val dir = Files.createTempDirectory("lsmsgpack-ide-")
    System.setProperty("LSMSGPACK_IDE_DIR", dir.toString())
    val handler = FakeHandler(sample)
    val bridge = BridgeServer(handler)
    try {
      val port = bridge.port
      assertTrue(port > 0)

      // A stale lock file (a process that is gone) is removed
      Files.writeString(dir.resolve("stale.json"), """{"pid":2147483646,"port":1,"token":"x"}""")
      val pid = ProcessHandle.current().pid()
      val file = bridge.writeLockFile(LockInfo("rider", "Fake 1.0", pid, listOf("/w")))
      assertFalse(Files.exists(dir.resolve("stale.json")))
      val lock = JsonParser.parseString(Files.readString(file)).asJsonObject
      assertEquals(JsonParser.parseString("""{"ide":"rider","name":"Fake 1.0","pid":$pid,"port":$port,"token":"${bridge.token}","workspaceFolders":["/w"]}"""), lock)
      if (!System.getProperty("os.name").startsWith("Windows"))
        assertEquals("rw-------", PosixFilePermissions.toString(Files.getPosixFilePermissions(file)))
      bridge.updateWorkspaceFolders(listOf("/w", "/x"))
      assertEquals(2, JsonParser.parseString(Files.readString(file)).asJsonObject.getAsJsonArray("workspaceFolders").size())

      assertEquals("Wrong token.", request(port, body("wrong", "status")).get("error").asString)
      val status = request(port, body(bridge.token, "status")).getAsJsonObject("result")
      assertEquals(7, status.getAsJsonObject("frame").get("line").asInt)
      assertEquals("paths", status.get("expressions").asString)
      val read = request(port, body(bridge.token, "read", JsonObject().apply { addProperty("expression", "data"); addProperty("maxBytes", 100) }))
      assertEquals(sample.size, Base64.getDecoder().decode(read.getAsJsonObject("result").get("base64").asString).size)
      assertFalse(read.getAsJsonObject("result").has("warning")) // nulls are left out
      assertEquals("data", handler.reads[0].expression)
      assertNull(handler.reads[0].schemaId)
      assertEquals(100, handler.reads[0].maxBytes)
      assertTrue(request(port, body(bridge.token, "read", JsonObject().apply { addProperty("expression", "nope") })).get("error").asString.contains("CS0103"))
      assertTrue(request(port, body(bridge.token, "read", JsonObject())).get("error").asString.contains("expression is missing"))
      assertTrue(request(port, body(bridge.token, "shutdown")).get("error").asString.contains("Unknown method"))
      assertTrue(bridge.handle("{oops").get("error").asString.contains("Not JSON"))

      bridge.close()
      assertFalse(Files.exists(file))
    } finally {
      bridge.close()
      System.clearProperty("LSMSGPACK_IDE_DIR")
      dir.toFile().deleteRecursively()
    }
  }

  @Test
  fun theMcpServerReadsThroughTheBridge() {
    val handler = FakeHandler(sample)
    val bridge = BridgeServer(handler)
    // As an IDE that starts the server passes the port and token (an agent's server finds them in the lock file)
    val server = ProcessBuilder(System.getenv("DOTNET") ?: "dotnet", System.getProperty("lsmsgpack.mcp")).apply {
      environment()["LSMSGPACK_IDE_PORT"] = bridge.port.toString()
      environment()["LSMSGPACK_IDE_TOKEN"] = bridge.token
      redirectError(ProcessBuilder.Redirect.DISCARD)
    }.start()
    try {
      val input = server.outputStream.bufferedWriter(StandardCharsets.UTF_8)
      val output = server.inputStream.bufferedReader(StandardCharsets.UTF_8)
      var id = 0
      fun send(message: JsonObject) {
        input.write(message.toString() + "\n")
        input.flush()
      }
      fun call(method: String, params: JsonObject): JsonObject {
        val current = ++id
        send(JsonObject().apply { addProperty("jsonrpc", "2.0"); addProperty("id", current); addProperty("method", method); add("params", params) })
        while (true) {
          val line = output.readLine() ?: throw AssertionError("The MCP server stopped.")
          val message = JsonParser.parseString(line).asJsonObject
          if (message.get("id")?.asInt == current)
            return message
        }
      }
      fun tool(name: String, arguments: String) = call("tools/call", JsonObject().apply { addProperty("name", name); add("arguments", JsonParser.parseString(arguments)) })
        .getAsJsonObject("result")
      fun text(result: JsonObject) = result.getAsJsonArray("content")[0].asJsonObject.get("text").asString

      val init = call("initialize", JsonParser.parseString("""{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"test","version":"1"}}""").asJsonObject)
      assertEquals("lsmsgpack", init.getAsJsonObject("result").getAsJsonObject("serverInfo").get("name").asString)
      send(JsonParser.parseString("""{"jsonrpc":"2.0","method":"notifications/initialized"}""").asJsonObject)

      val status = text(tool("msgpack_debug_status", "{}"))
      assertTrue(status, status.contains("Paused in Main at /w/Program.cs:7"))

      val locals = text(tool("msgpack_debug_locals", "{}"))
      assertTrue(locals, locals.contains("* data : byte[]"))

      val read = tool("msgpack_debug_read", """{"expression":"data","maxNodes":20}""")
      assertFalse(text(read), read.get("isError").asBoolean)
      assertTrue(text(read), text(read).contains("MsgPack \"doc1\" 400 bytes from data (byte[], Launch)"))
      assertTrue(text(read), text(read).contains("\"Null type:\""))
      assertEquals(1, handler.reads.size)

      val missing = tool("msgpack_debug_read", """{"expression":"nope"}""")
      assertTrue(missing.get("isError").asBoolean)
      assertTrue(text(missing).contains("CS0103"))
    } finally {
      server.outputStream.close()
      if (!server.waitFor(10, TimeUnit.SECONDS))
        server.destroyForcibly()
      bridge.close()
    }
  }
}
