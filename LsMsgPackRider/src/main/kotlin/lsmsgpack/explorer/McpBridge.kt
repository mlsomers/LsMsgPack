package lsmsgpack.explorer

import com.google.gson.Gson
import com.google.gson.JsonObject
import com.google.gson.JsonParser
import java.io.ByteArrayOutputStream
import java.io.IOException
import java.net.InetAddress
import java.net.ServerSocket
import java.net.Socket
import java.net.SocketException
import java.net.SocketTimeoutException
import java.nio.charset.StandardCharsets
import java.nio.file.Files
import java.nio.file.Path
import java.nio.file.StandardCopyOption
import java.nio.file.attribute.PosixFilePermissions
import java.security.MessageDigest
import java.security.SecureRandom
import java.util.concurrent.ExecutorService
import java.util.concurrent.Executors

// The bridge between the MCP server (LsMsgPackMcpServer, .NET) and the debugger of the IDE: a port of the VS Code extension's mcpBridge.ts.
// A server on 127.0.0.1 that answers one JSON line per connection ({"token", "method", "params"} → {"result"} or {"error"}), and a lock file
// that tells MCP servers started by agents (Claude Code, Junie, Cursor...) where it is. No dependency on the IDE, so it can be tested on its own.

class FrameInfo(val name: String, val source: String? = null, val line: Int? = null, val session: String? = null)

class SessionInfo(val id: String, val name: String, val type: String, val active: Boolean)

class StatusResult(
  val ide: String,
  val name: String,
  val workspaceFolders: List<String>,
  val sessions: List<SessionInfo>,
  val frame: FrameInfo?,
  /** "paths": only variable and member paths are read, "any": any expression */
  val expressions: String
)

class VariableInfo(val scope: String?, val name: String, val type: String?, val value: String?, val evaluateName: String?)

class LocalsResult(val frame: FrameInfo?, val variables: List<VariableInfo>, val truncated: Boolean)

class ReadRequest(
  val expression: String,
  /** Read the schema with this id from the SchemaStore that the expression refers to */
  val schemaId: String? = null,
  val maxBytes: Int? = null
)

class ReadResponse(val base64: String, val description: String, val length: Int, val session: String, val warning: String? = null)

/** What the IDE does for the requests (McpService implements it with the debugger). Called on a thread of the bridge, may block. */
interface BridgeHandler {
  fun status(): StatusResult
  fun locals(maxVariables: Int): LocalsResult
  fun read(request: ReadRequest): ReadResponse
}

class LockInfo(val ide: String, val name: String, val pid: Long, val workspaceFolders: List<String>)

class BridgeServer(private val handler: BridgeHandler) : AutoCloseable {
  private val server = ServerSocket(0, 50, InetAddress.getLoopbackAddress())
  private val threads: ExecutorService = Executors.newCachedThreadPool { run -> Thread(run, "MsgPack MCP bridge").also { it.isDaemon = true } }
  private var lockFile: Path? = null
  private var info: LockInfo? = null

  val token: String = ByteArray(24).also { SecureRandom().nextBytes(it) }.joinToString("") { "%02x".format(it) }

  /** The port on 127.0.0.1 (a free one) */
  val port: Int get() = server.localPort

  init {
    threads.execute {
      while (!server.isClosed) {
        val socket = try {
          server.accept()
        } catch (_: IOException) {
          break // closed
        }
        threads.execute { serve(socket) }
      }
    }
  }

  /**
   * Writes (or rewrites, e.g. when projects are opened or closed) the lock file, readable by the user only.
   * Lock files of processes that are gone are removed.
   */
  @Synchronized
  fun writeLockFile(info: LockInfo): Path {
    this.info = info
    val dir = lockDirectory()
    Files.createDirectories(dir)
    restrict(dir, "rwx------")
    removeStaleLockFiles(dir)
    val file = lockFile ?: dir.resolve("${info.pid}-$port.json")
    val content = JsonObject().apply {
      addProperty("ide", info.ide)
      addProperty("name", info.name)
      addProperty("pid", info.pid)
      addProperty("port", port)
      addProperty("token", token)
      add("workspaceFolders", Json.toJsonTree(info.workspaceFolders))
    }
    // Written aside and renamed, so a reader never sees half a file
    val temp = dir.resolve("${file.fileName}.${ProcessHandle.current().pid()}.tmp")
    Files.writeString(temp, content.toString(), StandardCharsets.UTF_8)
    restrict(temp, "rw-------")
    Files.move(temp, file, StandardCopyOption.REPLACE_EXISTING, StandardCopyOption.ATOMIC_MOVE)
    lockFile = file
    return file
  }

  @Synchronized
  fun updateWorkspaceFolders(folders: List<String>) {
    val current = info ?: return
    if (lockFile != null && current.workspaceFolders != folders)
      writeLockFile(LockInfo(current.ide, current.name, current.pid, folders))
  }

  @Synchronized
  override fun close() {
    try {
      server.close()
    } catch (_: IOException) {
    }
    threads.shutdownNow()
    lockFile?.let {
      try {
        Files.deleteIfExists(it)
      } catch (_: IOException) {
      }
    }
    lockFile = null
  }

  private fun serve(socket: Socket) {
    socket.use {
      try {
        socket.soTimeout = 10_000 // until the request arrives; reading a large value may take a while after it
        val line = readLine(socket) ?: return
        val response = if (line.length > MaxRequestLength) error("Request too long.") else handle(line)
        socket.getOutputStream().apply {
          write((response.toString() + "\n").toByteArray(StandardCharsets.UTF_8))
          flush()
        }
        socket.shutdownOutput()
      } catch (_: SocketTimeoutException) {
      } catch (_: SocketException) {
      } catch (_: IOException) {
      }
    }
  }

  /** The request line, null when the connection ends without one; longer than [MaxRequestLength] is cut there (and refused). */
  private fun readLine(socket: Socket): String? {
    val input = socket.getInputStream()
    val bytes = ByteArrayOutputStream()
    while (bytes.size() <= MaxRequestLength) {
      val b = input.read()
      if (b < 0)
        return null
      if (b == '\n'.code)
        return bytes.toString(StandardCharsets.UTF_8)
      bytes.write(b)
    }
    return bytes.toString(StandardCharsets.UTF_8)
  }

  /** Handles one request line (public for tests). */
  fun handle(line: String): JsonObject {
    val request = try {
      JsonParser.parseString(line).asJsonObject
    } catch (_: Exception) {
      return error("Not JSON.")
    }
    val given = request.string("token")
    if (given == null || !MessageDigest.isEqual(given.toByteArray(StandardCharsets.UTF_8), token.toByteArray(StandardCharsets.UTF_8)))
      return error("Wrong token.")
    val params = request.get("params")?.takeIf { it.isJsonObject }?.asJsonObject ?: JsonObject()
    return try {
      when (val method = request.get("method")?.takeIf { it.isJsonPrimitive }?.asString) {
        "status" -> result(handler.status())
        "locals" -> result(handler.locals(params.number("maxVariables")?.toInt() ?: 300))
        "read" -> {
          val expression = params.string("expression")
          if (expression.isNullOrBlank())
            error("The expression is missing.")
          else
            result(handler.read(ReadRequest(expression, params.string("schemaId"), params.number("maxBytes")?.toInt())))
        }
        else -> error("Unknown method: $method")
      }
    } catch (e: Exception) {
      error(e.message ?: e.toString())
    }
  }

  private fun result(value: Any): JsonObject = JsonObject().apply { add("result", Json.toJsonTree(value)) }

  private fun error(message: String): JsonObject = JsonObject().apply { addProperty("error", message) }

  companion object {
    /** Longer requests are refused (they only hold an expression) */
    const val MaxRequestLength = 64 * 1024

    /** Leaves out nulls, as the other IDEs do (a frame is missing while the program runs) */
    private val Json = Gson()

    /** Where the lock files are: ~/.lsmsgpack/ide, or LSMSGPACK_IDE_DIR (a system property of the same name for tests) */
    fun lockDirectory(): Path {
      val dir = System.getProperty("LSMSGPACK_IDE_DIR") ?: System.getenv("LSMSGPACK_IDE_DIR")
      if (!dir.isNullOrBlank())
        return Path.of(dir)
      return Path.of(System.getProperty("user.home"), ".lsmsgpack", "ide")
    }

    /** Unix permissions (the user only); on Windows the user profile already keeps others out. */
    private fun restrict(path: Path, permissions: String) {
      try {
        Files.setPosixFilePermissions(path, PosixFilePermissions.fromString(permissions))
      } catch (_: UnsupportedOperationException) {
      }
    }

    private fun removeStaleLockFiles(dir: Path) {
      val files = try {
        Files.list(dir).use { list -> list.filter { it.fileName.toString().endsWith(".json") }.toList() }
      } catch (_: IOException) {
        return
      }
      for (file in files) {
        try {
          val pid = JsonParser.parseString(Files.readString(file)).asJsonObject.number("pid")?.toLong() ?: continue
          if (pid > 0 && !ProcessHandle.of(pid).map { it.isAlive }.orElse(false))
            Files.deleteIfExists(file)
        } catch (_: Exception) {
          // being written by another IDE, or not ours
        }
      }
    }

    private fun JsonObject.string(name: String): String? = get(name)?.takeIf { it.isJsonPrimitive && it.asJsonPrimitive.isString }?.asString

    private fun JsonObject.number(name: String): Number? = get(name)?.takeIf { it.isJsonPrimitive && it.asJsonPrimitive.isNumber }?.asNumber

    /**
     * A variable or member path, as an agent may read it without approval: names joined by dots, indexes with numbers or string literals
     * (e.g. buffer, this._payload, response.Content, items[2].Data, map["key"]). No calls, operators or assignments, so the evaluation
     * has no side effects other than property getters.
     */
    fun isSimplePath(expression: String): Boolean = SimplePath.matches(expression)

    private const val Name = """[A-Za-z_$@][\w$]*"""
    private const val Index = """\[\s*(?:\d+|"[^"\\]*"|'[^'\\]*')\s*]"""
    // C#'s null-forgiving ! may follow any part (x!.y, x![0])
    private val SimplePath = Regex("""^\s*$Name(?:\s*!?\s*(?:\??\.\s*$Name|\??$Index))*\s*!?\s*$""")

    /** The expression that evaluates to the bytes of a schema in a SchemaStore of LsMsgPack (.NET only). */
    fun schemaExpression(store: String, schemaId: String): String {
      if (!Regex("^[0-9a-fA-F]{32}$").matches(schemaId))
        throw IllegalArgumentException("Not a schema id: $schemaId")
      return """((LsMsgPack.SchemaStore)($store)).GetSchema(LsMsgPack.SchemaId.Parse("$schemaId"))"""
    }

    /**
     * The command of the .NET tool (dotnet tool install -g LsMsgPack.Mcp) when it is installed: "lsmsgpack-mcp" when it is on the PATH,
     * otherwise its path in the folder of global tools (~/.dotnet/tools, not always on the PATH of an agent started from the desktop).
     */
    fun findMcpTool(env: Map<String, String> = System.getenv(), windows: Boolean = System.getProperty("os.name").startsWith("Windows"),
                    exists: (String) -> Boolean = { Files.isRegularFile(Path.of(it)) }): String? {
      val file = if (windows) "lsmsgpack-mcp.exe" else "lsmsgpack-mcp"
      val separator = if (windows) '\\' else '/'
      val join = { folder: String, name: String -> folder.trimEnd(separator) + separator + name }
      val pathVariable = env["PATH"] ?: env["Path"] ?: ""
      for (folder in pathVariable.split(if (windows) ';' else ':')) {
        if (folder.isNotEmpty() && exists(join(folder, file)))
          return "lsmsgpack-mcp"
      }
      val home = env["DOTNET_CLI_HOME"] ?: (if (windows) env["USERPROFILE"] else env["HOME"]) ?: System.getProperty("user.home")
      val tool = join(join(join(home, ".dotnet"), "tools"), file)
      return if (exists(tool)) tool else null
    }
  }
}
