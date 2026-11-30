package lsmsgpack.explorer

import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertThrows
import org.junit.Assert.assertTrue
import org.junit.Test
import java.util.Base64

/**
 * Reading bytes from the debugger with a fake C# debugger: the cases of the VS Code extension's test/debugBytes.test.js for .NET.
 */
class DebugBytesTest {
  private val sample = ByteArray(1000) { (it * 7).toByte() }

  private class Variable(val kind: String, val types: List<String>, var bytes: ByteArray = ByteArray(0), val seekable: Boolean = false, var position: Int = 0,
                         val name: String = "", val text: String = "", val declaredAsTypeParameter: Boolean = false)

  /** Evaluates the expressions the reader sends for a few variables. Strings longer than [maxString] characters are shortened, as debuggers do. */
  private inner class FakeDebugger(private val maxString: Int = Int.MAX_VALUE) : DebugAccess {
    val program = mapOf(
      "buf" to Variable("bytes", listOf("byte[]", "System.Collections.Generic.IEnumerable<byte>"), sample),
      "list" to Variable("bytes", listOf("System.Collections.Generic.IEnumerable<byte>"), sample),
      "ms" to Variable("bytes", listOf("System.IO.MemoryStream", "System.IO.Stream"), sample),
      "fs" to Variable("stream", listOf("System.IO.Stream"), sample, seekable = true, position = 5, name = "FileStream"),
      "ns" to Variable("stream", listOf("System.IO.Stream"), sample, seekable = false, name = "NetworkStream"),
      "text" to Variable("string", listOf("string"), text = Base64.getEncoder().encodeToString(sample)),
      "mem" to Variable("bytes", listOf("System.Memory<byte>"), sample),
      // T value holding a byte[]: the debugger compiles against the declared type
      "generic" to Variable("bytes", listOf("byte[]", "System.Collections.Generic.IEnumerable<byte>"), sample, declaredAsTypeParameter = true),
      "nothing" to Variable("null", emptyList()),
      "number" to Variable("other", listOf("int")))
    val fullRequests = ArrayList<String>()

    private fun str(text: String): String {
      val quoted = "\"$text\""
      return if (quoted.length > maxString) quoted.substring(0, maxString) + "..." else quoted
    }

    private fun target(expression: String): Variable {
      for (match in Regex("""\((\w+)\)""").findAll(expression)) {
        val variable = program[match.groupValues[1]] ?: continue
        if (variable.declaredAsTypeParameter && !expression.contains("(object)(${match.groupValues[1]})"))
          throw DebugException("error CS1503: Argument 1: cannot convert from 'T': $expression")
        return variable
      }
      throw DebugException("error CS0103: The name does not exist: $expression")
    }

    override fun evaluate(expression: String, full: Boolean): String {
      if (full)
        fullRequests.add(expression)
      Regex("""^\((\w+)\) == null$""").find(expression)?.let { return (program.getValue(it.groupValues[1]).kind == "null").toString() }
      Regex("""^\((\w+)\) is (.+)$""").find(expression)?.let {
        if (it.groupValues[2].startsWith("System.Net.Http"))
          throw DebugException("The type or namespace name 'Http' does not exist")
        return program.getValue(it.groupValues[1]).types.contains(it.groupValues[2]).toString()
      }
      val variable = target(expression)
      Regex("""^System\.Convert\.ToBase64String\(new System\.IO\.BinaryReader\(.*\)\.ReadBytes\((\d+)\)\)$""").find(expression)?.let {
        val end = minOf(variable.bytes.size, variable.position + it.groupValues[1].toInt())
        val part = variable.bytes.copyOfRange(variable.position, end)
        variable.position = end
        return str(Base64.getEncoder().encodeToString(part))
      }
      Regex("""^System\.Convert\.ToBase64String\(.*, (\d+), (\d+)\)$""").find(expression)?.let {
        val start = it.groupValues[1].toInt()
        return str(Base64.getEncoder().encodeToString(variable.bytes.copyOfRange(start, start + it.groupValues[2].toInt())))
      }
      Regex("""\.Seek\((\d+), System\.IO\.SeekOrigin\.Begin\)$""").find(expression)?.let {
        assertTrue(variable.seekable)
        variable.position = it.groupValues[1].toInt()
        return variable.position.toString()
      }
      Regex("""\.Substring\((\d+), (\d+)\)$""").find(expression)?.let {
        val start = it.groupValues[1].toInt()
        return str(variable.text.substring(start, minOf(variable.text.length, start + it.groupValues[2].toInt())))
      }
      return when {
        expression.endsWith(".CanRead") -> "true"
        expression.endsWith(".CanSeek") -> variable.seekable.toString()
        expression.endsWith(".Position") -> variable.position.toString()
        expression.endsWith(".GetType().Name") -> str(variable.name)
        expression.endsWith(".Length") -> (if (variable.kind == "string") variable.text.length else variable.bytes.size).toString()
        else -> throw DebugException("Unexpected expression: $expression")
      }
    }
  }

  private fun options(chunkSize: Int = 300, maxBytes: Int = 1 shl 20, confirm: Boolean = true, cancelled: Boolean = false) =
    ReadOptions(chunkSize = chunkSize, maxBytes = maxBytes, confirmConsume = { confirm }, isCancelled = { cancelled })

  @Test
  fun numbersAsDebuggersShowThem() {
    assertEquals(400L, DotNetReader.parseInteger("400"))
    assertEquals(400L, DotNetReader.parseInteger("0x00000190"))
    assertEquals(400L, DotNetReader.parseInteger("400L"))
    assertThrows(DebugException::class.java) { DotNetReader.parseInteger("abc") }
    assertEquals("abc", DotNetReader.unquote("\"abc\""))
    assertEquals("a\"b", DotNetReader.unquote("@\"a\"\"b\""))
    assertEquals("a\nb", DotNetReader.unquote("\"a\\nb\""))
    assertEquals("plain", DotNetReader.unquote(" plain "))
  }

  @Test
  fun theTypesOfDotNet() {
    for ((name, description) in listOf("generic" to "byte[]", "buf" to "byte[]", "list" to "IEnumerable<byte>", "ms" to "MemoryStream", "mem" to "Memory<byte>", "text" to "string")) {
      val debugger = FakeDebugger()
      val result = DotNetReader(debugger, name, options()).read()
      assertArrayEquals(name, sample, result.bytes)
      assertEquals(name, description, result.description)
      assertNull(name, result.warning)
    }
  }

  @Test
  fun chunksAskForTheFullValue() {
    val debugger = FakeDebugger()
    DotNetReader(debugger, "buf", options()).read()
    assertTrue(debugger.fullRequests.isNotEmpty())
    assertTrue(debugger.fullRequests.all { it.startsWith("System.Convert.ToBase64String(") })
  }

  @Test
  fun aSeekableStreamIsReadFromTheStartAndPutBackAtItsPosition() {
    val debugger = FakeDebugger()
    val result = DotNetReader(debugger, "fs", options()).read()
    assertArrayEquals(sample, result.bytes)
    assertEquals("FileStream", result.description)
    assertEquals(5, debugger.program.getValue("fs").position)
  }

  @Test
  fun aStreamThatCannotSeekIsReadAfterConfirmingFromWhereItIs() {
    val refused = FakeDebugger()
    refused.program.getValue("ns").position = 10
    assertThrows(CancelledException::class.java) { DotNetReader(refused, "ns", options(confirm = false)).read() }
    val debugger = FakeDebugger()
    debugger.program.getValue("ns").position = 10
    val result = DotNetReader(debugger, "ns", options()).read()
    assertArrayEquals(sample.copyOfRange(10, sample.size), result.bytes)
    assertTrue(result.warning!!.contains("cannot seek"))
  }

  @Test
  fun chunksGetSmallerWhenTheDebuggerShortensLongStrings() {
    val result = DotNetReader(FakeDebugger(150), "buf", options(chunkSize = 3000)).read()
    assertArrayEquals(sample, result.bytes)
  }

  @Test
  fun atMostMaxBytesAreReadWithAWarning() {
    val result = DotNetReader(FakeDebugger(), "buf", options(maxBytes = 100)).read()
    assertArrayEquals(sample.copyOf(100), result.bytes)
    assertTrue(result.warning!!.contains("first 100 of 1000 bytes"))
  }

  @Test
  fun nullAndOtherTypesAreRefusedCancellingStopsReading() {
    assertTrue(assertThrows(DebugException::class.java) { DotNetReader(FakeDebugger(), "nothing", options()).read() }.message!!.contains("null"))
    assertTrue(assertThrows(DebugException::class.java) { DotNetReader(FakeDebugger(), "number", options()).read() }.message!!.contains("Not a byte array"))
    assertThrows(CancelledException::class.java) { DotNetReader(FakeDebugger(), "buf", options(cancelled = true)).read() }
  }

  @Test
  fun theExpressionUnderTheCursorUpToThePartClicked() {
    val line = "      byte[] buffer = item.ToBytes(); this._payload.Data[2].Length"
    fun at(text: String) = line.indexOf(text) + 1 // inside the word
    assertEquals("buffer", DotNetReader.expressionAt(line, at("buffer")))
    assertEquals("item", DotNetReader.expressionAt(line, at("item")))
    assertEquals("item.ToBytes()", DotNetReader.expressionAt(line, at("ToBytes")))
    assertEquals("this._payload", DotNetReader.expressionAt(line, at("_payload")))
    assertEquals("this._payload.Data[2]", DotNetReader.expressionAt(line, at("Data")))
    assertEquals("buffer", DotNetReader.expressionAt(line, line.indexOf("buffer") + "buffer".length)) // right after the word
    assertNull(DotNetReader.expressionAt(line, 2)) // indentation
    assertEquals("response?.Content", DotNetReader.expressionAt("x = response ?. Content;", "x = response ?. Con".length))
  }

  @Test
  fun byteTypesGetTheLink() {
    for (type in listOf("byte[]", "System.Byte[]", "byte[16]", "byte[28]", "{byte[28]}", "System.Memory<byte>", "ReadOnlyMemory<System.Byte>", "List<byte>",
        "System.Collections.Generic.List<byte>", "ArraySegment<byte>", "System.IO.MemoryStream", "System.Net.Http.ByteArrayContent"))
      assertTrue(type, DebuggerBytes.isByteType(type))
    for (type in listOf(null, "", "string", "byte", "byte[][]", "byte[,]", "int[]", "List<int>", "Dictionary<string, byte>", "System.IO.FileStream", "MyMemory<byte>"))
      assertFalse(type.toString(), DebuggerBytes.isByteType(type))
  }
}
