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
    val length = parseInteger(access.evaluate("$array.Length"))
    val count = minOf(length, options.maxBytes.toLong()).toInt()
    val bytes = readChunks(count, options) { offset, n -> access.evaluate("System.Convert.ToBase64String($array, $offset, $n)", true) }
    return ReadResult(bytes, description, limitWarning(length, options))
  }

  /**
   * Like the Visual Studio visualizer: a seekable stream is read from the start and put back at its position,
   * any other stream is read from where it is, and the program cannot read those bytes any more.
   */
  private fun readStream(stream: String): ReadResult {
    if (!isTrue("$stream.CanRead"))
      throw DebugException("The stream cannot be read (CanRead is false).")
    val name = unquote(access.evaluate("$stream.GetType().Name"))
    val read = { n: Int -> access.evaluate("System.Convert.ToBase64String(new System.IO.BinaryReader($stream).ReadBytes($n))", true) }

    if (isTrue("$stream.CanSeek")) {
      val position = parseInteger(access.evaluate("$stream.Position"))
      val length = parseInteger(access.evaluate("$stream.Length"))
      val count = minOf(length, options.maxBytes.toLong()).toInt()
      try {
        val bytes = readChunks(count, options) { offset, n ->
          access.evaluate("$stream.Seek($offset, System.IO.SeekOrigin.Begin)")
          read(n)
        }
        return ReadResult(bytes, name, limitWarning(length, options))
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
      checkCancelled(options)
      val n = minOf(size, options.maxBytes - parts.size())
      if (n <= 0)
        break
      val part = fromBase64(unquote(read(n))) ?: throw DebugException("The debugger did not return the bytes of the stream as base64.")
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
    val length = parseInteger(access.evaluate("$text.Length"))
    val size = maxOf(1024, options.chunkSize)
    val value = StringBuilder()
    var offset = 0L
    while (offset < length) {
      checkCancelled(options)
      val n = minOf(size.toLong(), length - offset)
      val part = unquote(access.evaluate("$text.Substring($offset, $n)", true))
      if (part.isEmpty())
        throw DebugException("The debugger returned an empty part of the string.")
      value.append(part)
      offset += part.length
    }
    return ReadResult(options.parseText(value.toString()), "string")
  }

  companion object {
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

    private fun checkCancelled(options: ReadOptions) {
      if (options.isCancelled())
        throw CancelledException()
    }

    private fun limitWarning(length: Long, options: ReadOptions): String? =
      if (length > options.maxBytes) "Only the first ${options.maxBytes} of $length bytes were read (Settings | Tools | MsgPack Explorer)." else null

    private fun fromBase64(text: String): ByteArray? = try {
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
}
