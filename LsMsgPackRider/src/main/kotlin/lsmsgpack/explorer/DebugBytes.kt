package lsmsgpack.explorer

import java.util.Base64

/**
 * The evaluations the reader needs, in the selected stack frame of a paused program. Called on a background thread, blocks until the debugger answers.
 */
interface DebugAccess {
  /**
   * The value of an expression as the debugger shows it (a string with its quotes). [full]: a long string completely, not shortened for display
   * (the base64 chunks of the bytes).
   * @throws DebugException with the debugger's message
   */
  fun evaluate(expression: String, full: Boolean = false): String

  /**
   * The value of an expression as a node of the Variables (its text and whether it has children), for [DebugBytes.readFromVariable].
   * @throws DebugException with the debugger's message
   */
  fun evaluateNode(expression: String): DebugNode = throw DebugException("The debugger does not show the elements of $expression.")

  /**
   * The children the debugger shows for [node]: at least [max] when it has that many (more pages loaded as needed, the "N more" of the
   * Variables), all of them when it has fewer.
   */
  fun children(node: DebugNode, max: Int): List<DebugNode> = emptyList()
}

/** A value as the debugger's Variables show it. [handle]: what [DebugAccess.children] needs to find its children (the IDE's XValue). */
class DebugNode(val name: String, val value: String, val type: String?, val hasChildren: Boolean, val handle: Any? = null)

/** The language the debugger evaluates expressions in, from the debug session (see [DebugLanguage.of]). */
enum class DebugLanguage {
  DotNet, JavaScript, Python, Other;

  companion object {
    /**
     * The language of the first of [names] that tells it: the file type of the selected frame's source (C#, TypeScript, Python...), of the
     * debugger's editors, then the class names of the debug process (DotNetDebugProcess, NodeChromeDebugProcess, PyDebugProcess...).
     */
    fun of(names: List<String?>): DebugLanguage {
      for (name in names) {
        val n = name?.lowercase() ?: continue
        when {
          DotNetNames.any { n.contains(it) } -> return DotNet
          JavaScriptNames.any { n.contains(it) } -> return JavaScript
          PythonNames.any { n.contains(it) } -> return Python
        }
      }
      return Other
    }

    private val DotNetNames = listOf("c#", "f#", "vb.net", "razor", "dotnet", "mono", "unity")
    private val JavaScriptNames = listOf("javascript", "typescript", "ecmascript", "jsx", "vue", "svelte", "chromedebug", "nodejs", "nodedebug")
    private val PythonNames = listOf("python", "pydebug")
  }
}

class DebugException(message: String) : Exception(message)

class CancelledException : Exception("Cancelled")

class ReadOptions(
  /** Bytes per evaluation (as base64 text), made smaller when the debugger shortens long strings */
  val chunkSize: Int = 49152,
  /** Larger values are read up to this length */
  val maxBytes: Int = 16 * 1024 * 1024,
  /** Asked before a stream is read that cannot be put back (not seekable), false cancels */
  val confirmConsume: (String) -> Boolean = { true },
  /** Bytes read, and of how many (0: unknown) */
  val progress: (Long, Long) -> Unit = { _, _ -> },
  val isCancelled: () -> Boolean = { false },
  /** Text holding bytes (hex, base64...): the inspector's ByteText */
  val parseText: (String) -> ByteArray = { Base64.getDecoder().decode(it.trim()) }
)

class ReadResult(
  val bytes: ByteArray,
  /** What was read, e.g. "byte[]" or "MemoryStream" */
  val description: String,
  /** Shown to the user, e.g. when the value was longer than maxBytes */
  val warning: String? = null
)

/**
 * Reads the bytes of a value of the debugged program: a port of the VS Code extension's debugBytes.ts for .NET (Rider's debugger evaluates C#).
 * The same types as the Visual Studio visualizer (byte[], Stream, List<byte>, a base64 string, ByteArrayContent, HttpResponseMessage) and Memory<byte>,
 * any IEnumerable<byte>, ReadOnlySequence<byte>, HttpContent. The bytes come as base64 in chunks that get smaller when the debugger shortens strings.
 */
class DotNetReader(private val access: DebugAccess, expression: String, private val options: ReadOptions) {
  private val e = "($expression)"

  fun read(): ReadResult {
    if (isTrue("$e == null"))
      throw DebugException("The value is null.")
    if (isType("byte[]"))
      return readArray(cast("byte[]"), "byte[]")
    if (isType("System.IO.MemoryStream"))
      return readArray("${cast("System.IO.MemoryStream")}.ToArray()", "MemoryStream") // the whole stream, whatever its position, without moving it
    if (isType("System.IO.Stream"))
      return readStream(cast("System.IO.Stream"))
    if (isType("string"))
      return readText(cast("string"))
    if (isType("System.Net.Http.HttpResponseMessage"))
      return readArray("${cast("System.Net.Http.HttpResponseMessage")}.Content.ReadAsByteArrayAsync().Result", "HttpResponseMessage content")
    if (isType("System.Net.Http.HttpContent"))
      return readArray("${cast("System.Net.Http.HttpContent")}.ReadAsByteArrayAsync().Result", "HttpContent")
    if (isType("System.ReadOnlyMemory<byte>"))
      return readArray("${cast("System.ReadOnlyMemory<byte>")}.ToArray()", "ReadOnlyMemory<byte>")
    if (isType("System.Memory<byte>"))
      return readArray("${cast("System.Memory<byte>")}.ToArray()", "Memory<byte>")
    if (isType("System.Collections.Generic.IEnumerable<byte>")) // List<byte>, ArraySegment<byte>, ImmutableArray<byte>...
      return readArray("System.Linq.Enumerable.ToArray(${cast("System.Collections.Generic.IEnumerable<byte>")})", "IEnumerable<byte>")
    if (isType("System.Buffers.ReadOnlySequence<byte>"))
      return readArray("System.Buffers.BuffersExtensions.ToArray(${cast("System.Buffers.ReadOnlySequence<byte>")})", "ReadOnlySequence<byte>")
    throw DebugException("Not a byte array, stream, list of bytes, (base64) string or HTTP content.")
  }

  /**
   * The value as the type it was found to be: through object, because the debugger compiles the expression against the declared type
   * (a value declared as a type parameter holding a byte[] fails with CS1503 as an argument, a direct cast from T is CS0030).
   */
  private fun cast(type: String): String = "(($type)(object)$e)"

  private fun isType(type: String): Boolean = isTrue("$e is $type")

  private fun isTrue(expression: String): Boolean = try {
    access.evaluate(expression).trim().equals("true", ignoreCase = true)
  } catch (_: DebugException) {
    false // e.g. the type is not loaded in the program
  }

  private fun readArray(array: String, description: String): ReadResult {
    val length = DebugBytes.parseInteger(access.evaluate("$array.Length"))
    val count = minOf(length, options.maxBytes.toLong()).toInt()
    val bytes = DebugBytes.readChunks(count, options) { offset, n -> access.evaluate("System.Convert.ToBase64String($array, $offset, $n)", true) }
    return ReadResult(bytes, description, DebugBytes.limitWarning(length, options))
  }

  /**
   * Like the Visual Studio visualizer: a seekable stream is read from the start and put back at its position,
   * any other stream is read from where it is, and the program cannot read those bytes any more.
   */
  private fun readStream(stream: String): ReadResult {
    if (!isTrue("$stream.CanRead"))
      throw DebugException("The stream cannot be read (CanRead is false).")
    val name = DebugBytes.unquote(access.evaluate("$stream.GetType().Name"))
    val read = { n: Int -> access.evaluate("System.Convert.ToBase64String(new System.IO.BinaryReader($stream).ReadBytes($n))", true) }

    if (isTrue("$stream.CanSeek")) {
      val position = DebugBytes.parseInteger(access.evaluate("$stream.Position"))
      val length = DebugBytes.parseInteger(access.evaluate("$stream.Length"))
      val count = minOf(length, options.maxBytes.toLong()).toInt()
      try {
        val bytes = DebugBytes.readChunks(count, options) { offset, n ->
          access.evaluate("$stream.Seek($offset, System.IO.SeekOrigin.Begin)")
          read(n)
        }
        return ReadResult(bytes, name, DebugBytes.limitWarning(length, options))
      } finally {
        access.evaluate("$stream.Seek($position, System.IO.SeekOrigin.Begin)")
      }
    }

    if (!options.confirmConsume("The $name cannot seek: its bytes will be read from the current position and the program cannot read them any more."))
      throw CancelledException()
    // Small chunks: a shortened result cannot be read again
    val size = minOf(3072, maxOf(3, options.chunkSize / 3 * 3))
    val parts = java.io.ByteArrayOutputStream()
    while (true) {
      DebugBytes.checkCancelled(options)
      val n = minOf(size, options.maxBytes - parts.size())
      if (n <= 0)
        break
      val part = DebugBytes.fromBase64(DebugBytes.unquote(read(n))) ?: throw DebugException("The debugger did not return the bytes of the stream as base64.")
      parts.write(part)
      options.progress(parts.size().toLong(), 0)
      if (part.size < n)
        break
    }
    val total = parts.size()
    return ReadResult(parts.toByteArray(), name,
      if (total >= options.maxBytes) "Only the first $total bytes were read (Settings | Tools | MsgPack Explorer)." else "The stream cannot seek, the bytes read are gone for the program.")
  }

  /** A string holding the bytes (base64 like the Visual Studio visualizer, or hex...). */
  private fun readText(text: String): ReadResult {
    val length = DebugBytes.parseInteger(access.evaluate("$text.Length"))
    val size = maxOf(1024, options.chunkSize)
    val value = StringBuilder()
    var offset = 0L
    while (offset < length) {
      DebugBytes.checkCancelled(options)
      val n = minOf(size.toLong(), length - offset)
      val part = DebugBytes.unquote(access.evaluate("$text.Substring($offset, $n)", true))
      if (part.isEmpty())
        throw DebugException("The debugger returned an empty part of the string.")
      value.append(part)
      offset += part.length
    }
    return ReadResult(options.parseText(value.toString()), "string")
  }
}

/**
 * Reading the bytes of a value in the language of the debug session (a port of debugBytes.ts's readBytes): evaluating as that language allows
 * (.NET, JavaScript, Python), then the elements the debugger shows (any language), and the helpers the readers share.
 */
object DebugBytes {
  /**
   * Reads the bytes of [expression] (or of [node] when the expression cannot be evaluated or there is none).
   * Evaluating is tried first, as the [language] allows it, then the elements the debugger shows for the value.
   */
  fun read(access: DebugAccess, language: DebugLanguage, expression: String?, options: ReadOptions, node: DebugNode? = null): ReadResult {
    val errors = ArrayList<String>()
    if (expression != null) {
      try {
        when (language) {
          DebugLanguage.DotNet -> return DotNetReader(access, expression, options).read()
          DebugLanguage.JavaScript -> return readJavaScript(access, expression, options)
          DebugLanguage.Python -> return readPython(access, expression, options)
          DebugLanguage.Other -> {}
        }
      } catch (e: CancelledException) {
        throw e
      } catch (e: Exception) {
        errors.add(messageOf(e))
      }
    }

    // The elements as the debugger shows them, for any language (slow for large values)
    try {
      val target = node ?: expression?.let { access.evaluateNode(it) }
      if (target != null)
        return readFromVariable(access, target, options)
    } catch (e: CancelledException) {
      throw e
    } catch (e: Exception) {
      errors.add(messageOf(e))
    }
    throw DebugException(if (errors.isEmpty()) "Nothing to read." else errors.joinToString("\n"))
  }

  /** The message of a failed read: of the cause when the inspector's parsing failed (an ExecutionException of its future). */
  fun messageOf(e: Exception): String {
    val cause = if (e is java.util.concurrent.ExecutionException) e.cause ?: e else e
    return cause.message ?: cause.toString()
  }

  /**
   * JavaScript (Node.js, Chrome, Edge): Uint8Array, Buffer, ArrayBuffer, DataView, other typed arrays, arrays of numbers and (base64/hex) strings.
   */
  fun readJavaScript(access: DebugAccess, expression: String, options: ReadOptions): ReadResult {
    val value = "($expression)"
    val kind = unquote(access.evaluate("(function(v){return typeof v==='string'?'string':v==null?'null':Object.prototype.toString.call(v).slice(8,-1)})($value)"))
    if (kind == "null")
      throw DebugException("The value is null or undefined.")
    if (kind == "string")
      return ReadResult(options.parseText(unquote(access.evaluate(value, true))), "string")
    // The bytes as a Uint8Array (works without Buffer, in browsers too)
    val asBytes = "(function(v){return v instanceof ArrayBuffer?new Uint8Array(v):ArrayBuffer.isView(v)?new Uint8Array(v.buffer,v.byteOffset,v.byteLength):Uint8Array.from(v)})($value)"
    val length = parseInteger(access.evaluate("$asBytes.length"))
    val count = minOf(length, options.maxBytes.toLong()).toInt()
    val bytes = readChunks(count, options) { offset, n ->
      access.evaluate("(function(u){var s='';for(var i=0;i<u.length;i+=8192){s+=String.fromCharCode.apply(null,u.subarray(i,i+8192))}return btoa(s)})($asBytes.subarray($offset,${offset + n}))", true)
    }
    return ReadResult(bytes, kind, limitWarning(length, options))
  }

  /**
   * Python: bytes, bytearray, memoryview, io.BytesIO (getvalue, the position is kept), lists of ints and (base64/hex) strings.
   */
  fun readPython(access: DebugAccess, expression: String, options: ReadOptions): ReadResult {
    val value = "($expression)"
    val kind = unquote(access.evaluate("type($value).__name__"))
    if (kind == "NoneType")
      throw DebugException("The value is None.")
    if (kind == "str")
      return ReadResult(options.parseText(unquote(access.evaluate(value, true))), "str")
    val asBytes = "(lambda v: v.getvalue() if hasattr(v, 'getvalue') else bytes(v))($value)"
    val length = parseInteger(access.evaluate("len($asBytes)"))
    val count = minOf(length, options.maxBytes.toLong()).toInt()
    val bytes = readChunks(count, options) { offset, n ->
      access.evaluate("__import__('base64').b64encode($asBytes[$offset:${offset + n}]).decode('ascii')", true)
    }
    return ReadResult(bytes, kind, limitWarning(length, options))
  }

  /**
   * The elements the debugger shows for the value (any language): numbers, also in groups like [0..99] or [0 … 99], or a string holding the bytes.
   */
  fun readFromVariable(access: DebugAccess, node: DebugNode, options: ReadOptions): ReadResult {
    // No children: a string with the bytes (base64, hex, b'...')
    if (!node.hasChildren)
      return ReadResult(options.parseText(unquote(node.value)), node.type ?: "text")

    val values = java.io.ByteArrayOutputStream()
    var warning: String? = null
    fun add(parent: DebugNode): Boolean {
      // One more than fits: the warning when there are more
      val wanted = minOf(options.maxBytes.toLong() - values.size() + 1, Int.MAX_VALUE.toLong()).toInt()
      for (child in access.children(parent, wanted)) {
        checkCancelled(options)
        if (values.size() >= options.maxBytes) {
          warning = "Only the first ${options.maxBytes} bytes were read (Settings | Tools | MsgPack Explorer)."
          return false
        }
        val name = child.name.trim()
        if (ElementGroup.matches(name) && child.hasChildren) {
          if (!add(child)) // a group of elements
            return false
        } else if (ElementName.matches(name)) {
          values.write(parseByte(child.value, name))
          options.progress(values.size().toLong(), 0)
        }
      }
      return true
    }
    add(node)
    if (values.size() == 0) {
      // e.g. a string with children (its characters), or an object without elements
      return try {
        ReadResult(options.parseText(unquote(node.value)), node.type ?: "text")
      } catch (_: Exception) {
        throw DebugException("No byte elements found in ${node.name} (${node.value}).")
      }
    }
    return ReadResult(values.toByteArray(), node.type ?: "elements", warning)
  }

  private val ElementGroup = Regex("""^\[\s*\d+\s*(\.\.\.?|…|-)\s*\d+\s*]$""")
  private val ElementName = Regex("""^\[?\d+]?$""")

  /** An element as debuggers show it: 26, 0x1a, 0x1A '\x1a', 26 '\u001a', (byte)26... */
  fun parseByte(value: String, name: String): Int {
    val match = Regex("""^\s*(?:\(\w+\)\s*)?(0x[0-9a-fA-F]+|\d+)""").find(value)
    val number = match?.groupValues?.get(1)?.let { if (it.startsWith("0x")) it.substring(2).toIntOrNull(16) else it.toIntOrNull() }
    if (number == null || number < 0 || number > 255)
      throw DebugException("Element $name is not a byte: $value")
    return number
  }

  /** A number as debuggers show it: 400, 0x00000190 (hexadecimal display), 400L... */
  fun parseInteger(result: String): Long {
    val match = Regex("""-?0x[0-9a-fA-F]+|-?\d+""").find(result) ?: throw DebugException("Not a number: $result")
    val text = match.value
    return try {
      if (text.contains("0x")) java.lang.Long.parseLong(text.replace("0x", ""), 16) else text.toLong()
    } catch (_: NumberFormatException) {
      throw DebugException("Not a number: $result")
    }
  }

  /** The text of a string as debuggers show it: without the quotes of C# (also verbatim), JavaScript and Python, escapes resolved. */
  fun unquote(value: String): String {
    val trimmed = value.trim()
    val quoted = Regex("""^@?(["'`])([\s\S]*)\1$""").find(trimmed) ?: return trimmed
    val text = quoted.groupValues[2]
    if (trimmed.startsWith("@"))
      return text.replace("\"\"", "\"")
    return Regex("""\\(u[0-9a-fA-F]{4}|x[0-9a-fA-F]{2}|.)""").replace(text) {
      val escape = it.groupValues[1]
      when (escape[0]) {
        'n' -> "\n"
        'r' -> "\r"
        't' -> "\t"
        '0' -> "\u0000"
        'u', 'x' -> escape.substring(1).toInt(16).toChar().toString()
        else -> escape
      }
    }
  }

  /**
   * The expression at a position of a line of code, as the debugger's hover takes it: the member path up to the part under the cursor
   * (`this._buffer` for `_buffer` in `this._buffer.Length`), with indexers (`items[2].Data`) and calls without arguments (`item.ToBytes()`).
   */
  fun expressionAt(line: String, character: Int): String? {
    val part = """[A-Za-z_@$][\w$]*(?:\(\))?(?:\[[^\[\]]*])*"""
    val chain = Regex("""$part(?:\s*\??\.\s*$part)*""")
    for (match in chain.findAll(line)) {
      val start = match.range.first
      if (character < start || character > start + match.value.length)
        continue
      // Up to the end of the part under the cursor
      for (found in Regex(part).findAll(match.value)) {
        val end = start + found.range.first + found.value.length
        if (character <= end)
          return match.value.substring(0, end - start).replace(Regex("""\s+"""), "")
      }
      return match.value.replace(Regex("""\s+"""), "")
    }
    return null
  }

  internal fun checkCancelled(options: ReadOptions) {
    if (options.isCancelled())
      throw CancelledException()
  }

  internal fun limitWarning(length: Long, options: ReadOptions): String? =
    if (length > options.maxBytes) "Only the first ${options.maxBytes} of $length bytes were read (Settings | Tools | MsgPack Explorer)." else null

  internal fun fromBase64(text: String): ByteArray? = try {
    Base64.getDecoder().decode(text)
  } catch (_: IllegalArgumentException) {
    null // a shortened string usually ends with "..." instead of the quote
  }

  /**
   * Reads chunks of base64 text: chunk(offset, length) evaluates to the base64 of that range.
   * A chunk that comes back shorter (the debugger shortened the string) is read again in smaller parts.
   */
  fun readChunks(length: Int, options: ReadOptions, chunk: (Int, Int) -> String): ByteArray {
    val bytes = ByteArray(length)
    // A multiple of 3, so every chunk is base64 without padding in the middle
    var size = maxOf(3, options.chunkSize / 3 * 3)
    var offset = 0
    while (offset < length) {
      checkCancelled(options)
      val count = minOf(size, length - offset)
      val text = chunk(offset, count)
      val part = fromBase64(unquote(text))
      if (part == null || part.size != count) {
        if (size <= 3)
          throw DebugException("The debugger returned ${if (part != null) "${part.size} bytes" else "\"${text.take(40)}\""} where $count bytes were asked at offset $offset.")
        size = maxOf(3, size / 2 / 3 * 3)
        continue
      }
      System.arraycopy(part, 0, bytes, offset, count)
      offset += count
      options.progress(offset.toLong(), length.toLong())
    }
    return bytes
  }
}
