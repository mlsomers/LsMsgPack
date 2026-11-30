package lsmsgpack.explorer

import com.google.gson.Gson
import com.google.gson.JsonElement
import com.google.gson.JsonObject
import com.google.gson.JsonParser
import java.io.BufferedReader
import java.io.BufferedWriter
import java.io.IOException
import java.io.InputStreamReader
import java.io.OutputStreamWriter
import java.nio.charset.StandardCharsets
import java.util.Base64
import java.util.concurrent.CompletableFuture
import java.util.concurrent.ConcurrentHashMap

/**
 * Runs the inspector (LsMsgPackInspector, .NET: the backend of the VS Code extension) and talks to it: one JSON request per line on stdin, one response per line on stdout.
 * A port of the extension's inspectorClient.ts, without the IDE's API so it can be tested on its own.
 * The process starts with the first request and again with the next one after it stopped (the documents it had are gone then, see [generation]).
 *
 * @param dotnet The dotnet executable
 * @param assembly LsMsgPackInspector.dll
 */
class InspectorClient(private val dotnet: String, private val assembly: String) : AutoCloseable {
  private val gson = Gson()
  private val lock = Any()
  private var process: Process? = null
  private var input: BufferedWriter? = null
  private var nextId = 1
  private var started = 0
  private val stderr = StringBuilder()
  private val pending = ConcurrentHashMap<Int, CompletableFuture<JsonElement>>()

  /**
   * Changes when the process is started again (after it stopped): the documents it had are gone, they have to be loaded with their data again. 0 while it is not running.
   */
  val generation: Int
    get() = synchronized(lock) { if (process != null) started else 0 }

  /** Reads the data, or the document's data again with other settings (data null). */
  fun load(doc: String, data: ByteArray?, settings: LoadSettings): CompletableFuture<LoadResult> {
    val request = loadRequest(doc, settings)
    if (data != null)
      request.addProperty("data", Base64.getEncoder().encodeToString(data))
    return request(request).thenApply { gson.fromJson(it, LoadResult::class.java) }
  }

  /** Reads a file by itself, without having all of it in memory (it may be larger than an array can hold). */
  fun loadFile(doc: String, path: String, settings: LoadSettings): CompletableFuture<LoadResult> {
    val request = loadRequest(doc, settings)
    request.addProperty("path", path)
    return request(request).thenApply { gson.fromJson(it, LoadResult::class.java) }
  }

  fun search(doc: String, text: String, matchCase: Boolean): CompletableFuture<SearchResultModel> {
    val request = JsonObject()
    request.addProperty("method", "search")
    request.addProperty("doc", doc)
    request.addProperty("text", text)
    request.addProperty("matchCase", matchCase)
    return request(request).thenApply { gson.fromJson(it, SearchResultModel::class.java) }
  }

  /** The bytes written as text (hex, base64, delimited values, Python bytes literals: LsMsgPack.Inspector's ByteText), as the clipboard and the debugger give them. */
  fun parse(text: String): CompletableFuture<ByteArray> {
    val request = JsonObject()
    request.addProperty("method", "parse")
    request.addProperty("text", text)
    return request(request).thenApply { Base64.getDecoder().decode(it.asString) }
  }

  /** Forgets a document. */
  fun close(doc: String): CompletableFuture<Boolean> {
    synchronized(lock) {
      if (process == null)
        return CompletableFuture.completedFuture(true) // nothing to forget
    }
    val request = JsonObject()
    request.addProperty("method", "close")
    request.addProperty("doc", doc)
    return request(request).thenApply { true }
  }

  fun version(): CompletableFuture<String> {
    val request = JsonObject()
    request.addProperty("method", "version")
    return request(request).thenApply { it.asString }
  }

  /** Stops the process, the requests waiting for it fail. */
  override fun close() {
    val stopped: Process?
    synchronized(lock) {
      stopped = process
      process = null
      input = null
    }
    if (stopped != null) {
      try {
        stopped.outputStream.close() // the inspector stops at the end of its input
      } catch (_: IOException) {
      }
      stopped.destroy()
    }
    failAll(IOException("The MsgPack inspector was stopped."))
  }

  private fun loadRequest(doc: String, settings: LoadSettings): JsonObject {
    val request = JsonObject()
    request.addProperty("method", "load")
    request.addProperty("doc", doc)
    request.addProperty("continueOnError", settings.continueOnError)
    request.addProperty("endian", settings.endian)
    request.addProperty("displayLimit", settings.displayLimit)
    request.addProperty("objects", settings.objects)
    request.addProperty("showObjectsAt", settings.showObjectsAt)
    request.addProperty("lsMsgPackExtensions", settings.lsMsgPackExtensions)
    // The hex view reads the file, or has the bytes: no base64 copy of them in the answer
    request.addProperty("hexBytes", false)
    return request
  }

  private fun request(body: JsonObject): CompletableFuture<JsonElement> {
    val future = CompletableFuture<JsonElement>()
    try {
      synchronized(lock) {
        val writer = start()
        val id = nextId++
        body.addProperty("id", id)
        pending[id] = future
        try {
          writer.write(gson.toJson(body))
          writer.newLine()
          writer.flush()
        } catch (e: IOException) {
          pending.remove(id)
          throw e
        }
      }
    } catch (e: IOException) {
      future.completeExceptionally(e)
    }
    return future
  }

  /** The input of the running process, started when there is none. Called holding the lock. */
  private fun start(): BufferedWriter {
    input?.let { return it }
    stderr.setLength(0)
    val started: Process
    try {
      started = ProcessBuilder(dotnet, assembly).start()
    } catch (e: IOException) {
      throw IOException("Could not start \"$dotnet\": the MsgPack inspector needs the .NET runtime (8 or later). Install it, or set its path in Settings | Tools | MsgPack Explorer. (${e.message})", e)
    }
    process = started
    this.started++
    val writer = BufferedWriter(OutputStreamWriter(started.outputStream, StandardCharsets.UTF_8))
    input = writer
    Thread({ readResponses(started) }, "MsgPack inspector output").apply { isDaemon = true }.start()
    Thread({ readErrors(started) }, "MsgPack inspector errors").apply { isDaemon = true }.start()
    return writer
  }

  private fun readResponses(source: Process) {
    try {
      BufferedReader(InputStreamReader(source.inputStream, StandardCharsets.UTF_8)).use { reader ->
        while (true) {
          val line = reader.readLine() ?: break
          receive(line)
        }
      }
    } catch (_: IOException) {
      // stopped
    }
    // The end of the output: the process stopped (or was stopped). The requests belong to it, the next one starts it again.
    val code = try {
      source.waitFor()
    } catch (_: InterruptedException) {
      -1
    }
    val message: String
    synchronized(lock) {
      if (process !== source)
        return // stopped by close(), which failed its requests
      process = null
      input = null
      val errors = synchronized(stderr) { stderr.toString().trim() }
      message = "The MsgPack inspector stopped (exit code $code)." + if (errors.isEmpty()) "" else "\n$errors"
    }
    failAll(IOException(message))
  }

  private fun readErrors(source: Process) {
    try {
      BufferedReader(InputStreamReader(source.errorStream, StandardCharsets.UTF_8)).use { reader ->
        while (true) {
          val line = reader.readLine() ?: break
          synchronized(stderr) {
            stderr.append(line).append('\n')
            if (stderr.length > 4000)
              stderr.delete(0, stderr.length - 4000)
          }
        }
      }
    } catch (_: IOException) {
    }
  }

  private fun receive(line: String) {
    if (line.isBlank())
      return
    val response: JsonObject = try {
      JsonParser.parseString(line).asJsonObject
    } catch (_: RuntimeException) {
      return // not a response (e.g. something the runtime wrote)
    }
    val id = response.get("id")
    if (id == null || !id.isJsonPrimitive || !id.asJsonPrimitive.isNumber)
      return
    val future = pending.remove(id.asInt) ?: return
    val error = response.get("error")
    if (error != null && !error.isJsonNull)
      future.completeExceptionally(InspectorException(error.asString))
    else
      future.complete(response.get("result"))
  }

  private fun failAll(error: Exception) {
    val waiting = pending.values.toList()
    pending.clear()
    for (future in waiting)
      future.completeExceptionally(error)
  }
}

/** An error the inspector answered (the process keeps running). */
class InspectorException(message: String) : Exception(message)
