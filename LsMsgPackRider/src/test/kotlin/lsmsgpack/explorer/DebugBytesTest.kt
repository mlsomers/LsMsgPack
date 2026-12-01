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
 * Reading bytes from the debugger with fake debuggers (C#, JavaScript, Python, the elements of any debugger): the cases of the VS Code
 * extension's test/debugBytes.test.js.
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
    assertEquals(400L, DebugBytes.parseInteger("400"))
    assertEquals(400L, DebugBytes.parseInteger("0x00000190"))
    assertEquals(400L, DebugBytes.parseInteger("400L"))
    assertThrows(DebugException::class.java) { DebugBytes.parseInteger("abc") }
    assertEquals("abc", DebugBytes.unquote("\"abc\""))
    assertEquals("a\"b", DebugBytes.unquote("@\"a\"\"b\""))
    assertEquals("a\nb", DebugBytes.unquote("\"a\\nb\""))
    assertEquals("plain", DebugBytes.unquote(" plain "))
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
    assertEquals("buffer", DebugBytes.expressionAt(line, at("buffer")))
    assertEquals("item", DebugBytes.expressionAt(line, at("item")))
    assertEquals("item.ToBytes()", DebugBytes.expressionAt(line, at("ToBytes")))
    assertEquals("this._payload", DebugBytes.expressionAt(line, at("_payload")))
    assertEquals("this._payload.Data[2]", DebugBytes.expressionAt(line, at("Data")))
    assertEquals("buffer", DebugBytes.expressionAt(line, line.indexOf("buffer") + "buffer".length)) // right after the word
    assertNull(DebugBytes.expressionAt(line, 2)) // indentation
    assertEquals("response?.Content", DebugBytes.expressionAt("x = response ?. Content;", "x = response ?. Con".length))
  }

  @Test
  fun byteTypesGetTheLink() {
    for (type in listOf("byte[]", "System.Byte[]", "byte[16]", "byte[28]", "{byte[28]}", "System.Memory<byte>", "ReadOnlyMemory<System.Byte>", "List<byte>",
        "System.Collections.Generic.List<byte>", "ArraySegment<byte>", "System.IO.MemoryStream", "System.Net.Http.ByteArrayContent"))
      assertTrue(type, DebuggerBytes.isByteType(type))
    for (type in listOf(null, "", "string", "byte", "byte[][]", "byte[,]", "int[]", "List<int>", "Dictionary<string, byte>", "System.IO.FileStream", "MyMemory<byte>"))
      assertFalse(type.toString(), DebuggerBytes.isByteType(type))
  }

  @Test
  fun theLanguageOfTheSession() {
    assertEquals(DebugLanguage.DotNet, DebugLanguage.of(listOf("C#", "C#", "DotNetDebugProcess")))
    assertEquals(DebugLanguage.DotNet, DebugLanguage.of(listOf(null, null, "DotNetDebugProcess", "XDebugProcess"))) // a frame without source
    assertEquals(DebugLanguage.DotNet, DebugLanguage.of(listOf("F#")))
    assertEquals(DebugLanguage.JavaScript, DebugLanguage.of(listOf("TypeScript", "JavaScript", "NodeChromeDebugProcess")))
    assertEquals(DebugLanguage.JavaScript, DebugLanguage.of(listOf("HTML", null, "NodeChromeDebugProcess", "ChromeDebugProcess", "JavaScriptDebugProcess")))
    assertEquals(DebugLanguage.Python, DebugLanguage.of(listOf("Python", "Python", "PyDebugProcess")))
    assertEquals(DebugLanguage.Python, DebugLanguage.of(listOf(null, null, "PyDebugProcess")))
    assertEquals(DebugLanguage.Other, DebugLanguage.of(listOf("JAVA", "JAVA", "JavaDebugProcess", "XDebugProcess")))
    assertEquals(DebugLanguage.Other, DebugLanguage.of(listOf("ObjectiveC", null, "CidrDebugProcess")))
    assertEquals(DebugLanguage.Other, DebugLanguage.of(emptyList()))
  }

  /** A fake JavaScript or Python debugger: the bytes of "data" as base64 chunks, strings quoted as the language shows them. */
  private class ScriptDebugger(private val python: Boolean, private val kind: String = if (python) "bytes" else "Uint8Array",
                               private val bytes: ByteArray = ByteArray(0), private val text: String = "") : DebugAccess {
    val requests = ArrayList<String>()

    private fun str(text: String) = "'$text'"

    override fun evaluate(expression: String, full: Boolean): String {
      requests.add(expression)
      if (expression.contains("Object.prototype.toString") || expression.startsWith("type("))
        return str(kind)
      if (expression == "(data)")
        return str(text)
      if (expression.endsWith(".length") || expression.startsWith("len("))
        return bytes.size.toString()
      val range = (if (python) Regex("""\[(\d+):(\d+)]\)\.decode""") else Regex("""subarray\((\d+),(\d+)\)\)$""")).find(expression)
        ?: throw DebugException("Unexpected expression: $expression")
      val (start, end) = range.destructured
      assertTrue(full)
      return str(Base64.getEncoder().encodeToString(bytes.copyOfRange(start.toInt(), end.toInt())))
    }
  }

  @Test
  fun javaScriptAndPythonTheBytesInBase64Chunks() {
    for ((language, python) in listOf(DebugLanguage.JavaScript to false, DebugLanguage.Python to true)) {
      val debugger = ScriptDebugger(python, bytes = sample)
      val result = DebugBytes.read(debugger, language, "data", options())
      assertArrayEquals(language.name, sample, result.bytes)
      assertEquals(language.name, if (python) "bytes" else "Uint8Array", result.description)
      assertTrue(language.name, debugger.requests.size > 3) // in chunks of 300 bytes
      assertTrue(DebugBytes.read(ScriptDebugger(python, bytes = sample), language, "data", options(maxBytes = 100)).warning!!.contains("first 100 of 1000 bytes"))
    }
  }

  @Test
  fun javaScriptAndPythonStringsNullAndNone() {
    val hex = "81 A3 66"
    val parse = ReadOptions(parseText = { text -> assertEquals(hex, text); byteArrayOf(0x81.toByte(), 0xa3.toByte(), 0x66) })
    assertArrayEquals(byteArrayOf(0x81.toByte(), 0xa3.toByte(), 0x66), DebugBytes.read(ScriptDebugger(false, "string", text = hex), DebugLanguage.JavaScript, "data", parse).bytes)
    assertEquals("str", DebugBytes.read(ScriptDebugger(true, "str", text = hex), DebugLanguage.Python, "data", parse).description)
    assertTrue(assertThrows(DebugException::class.java) { DebugBytes.read(ScriptDebugger(false, "null"), DebugLanguage.JavaScript, "data", options()) }.message!!.contains("null or undefined"))
    assertTrue(assertThrows(DebugException::class.java) { DebugBytes.read(ScriptDebugger(true, "NoneType"), DebugLanguage.Python, "data", options()) }.message!!.contains("None"))
  }

  /** A debugger that only shows values: [tree] holds the children of the nodes by their handle, evaluating fails. */
  private class ElementsDebugger(private val tree: Map<Any, List<DebugNode>>, private val evaluated: DebugNode? = null) : DebugAccess {
    val asked = ArrayList<Int>()

    override fun evaluate(expression: String, full: Boolean): String = throw DebugException("error: use of undeclared identifier")

    override fun evaluateNode(expression: String): DebugNode = evaluated ?: throw DebugException("error: use of undeclared identifier")

    override fun children(node: DebugNode, max: Int): List<DebugNode> {
      asked.add(max)
      return tree[node.handle ?: return emptyList()] ?: emptyList()
    }
  }

  private fun element(index: Int, value: String) = DebugNode("[$index]", value, "unsigned char", false)

  @Test
  fun anyDebuggerTheElementsOfTheVariableAlsoInGroupsOfARange() {
    val tree = mapOf<Any, List<DebugNode>>(
      1 to listOf(DebugNode("[0..499]", "", null, true, 2), DebugNode("[500 … 999]", "", null, true, 3), DebugNode("Raw View", "", null, true, 9)),
      2 to (0 until 500).map { element(it, "0x" + Integer.toHexString(sample[it].toInt() and 0xff)) },
      3 to (500 until 1000).map { element(it, "${sample[it].toInt() and 0xff} '\\x1a'") },
      9 to listOf(element(0, "300")))
    val debugger = ElementsDebugger(tree)
    val result = DebugBytes.read(debugger, DebugLanguage.Other, null, options(), DebugNode("data", "unsigned char[1000]", "unsigned char[1000]", true, 1))
    assertArrayEquals(sample, result.bytes)
    assertEquals("unsigned char[1000]", result.description)
    assertNull(result.warning)
    assertEquals((1 shl 20) + 1, debugger.asked[0]) // one more than fits: a warning when there are more
  }

  @Test
  fun anyDebuggerElementsWithoutBracketsAtMostMaxBytesWithAWarning() {
    // Python's and Java's names: 0, 1, 2... next to len and other members
    val tree = mapOf<Any, List<DebugNode>>(1 to listOf(DebugNode("len", "1000", "int", false)) + (0 until 1000).map { DebugNode("$it", "${sample[it].toInt() and 0xff}", "int", false) })
    val result = DebugBytes.read(ElementsDebugger(tree), DebugLanguage.Other, null, options(maxBytes = 100), DebugNode("data", "byte[1000]", "byte[]", true, 1))
    assertArrayEquals(sample.copyOf(100), result.bytes)
    assertTrue(result.warning!!.contains("first 100 bytes"))
  }

  @Test
  fun anyDebuggerTheExpressionsNodeWhenTheReaderOfTheLanguageFails() {
    val tree = mapOf<Any, List<DebugNode>>(1 to (0 until 1000).map { element(it, "${sample[it].toInt() and 0xff}") })
    val evaluated = DebugNode("data", "{...}", "std::vector<unsigned char>", true, 1)
    // Python's reader fails first (the program is not Python after all): its error is kept for when the elements cannot be read either
    assertArrayEquals(sample, DebugBytes.read(ElementsDebugger(tree, evaluated), DebugLanguage.Python, "data", options()).bytes)
    val error = assertThrows(DebugException::class.java) { DebugBytes.read(ElementsDebugger(emptyMap()), DebugLanguage.Python, "data", options()) }
    assertEquals("error: use of undeclared identifier\nerror: use of undeclared identifier", error.message)
  }

  @Test
  fun anyDebuggerAStringValueHoldingTheBytes() {
    val parse = ReadOptions(parseText = { text -> assertEquals("81 A3 66", text); byteArrayOf(0x81.toByte(), 0xa3.toByte(), 0x66) })
    val result = DebugBytes.read(ElementsDebugger(emptyMap()), DebugLanguage.Other, null, parse, DebugNode("hex", "\"81 A3 66\"", "string", false))
    assertArrayEquals(byteArrayOf(0x81.toByte(), 0xa3.toByte(), 0x66), result.bytes)
    assertTrue(assertThrows(DebugException::class.java) {
      DebugBytes.read(ElementsDebugger(emptyMap()), DebugLanguage.Other, null, options(), DebugNode("item", "{Item}", "Item", true, 1))
    }.message!!.contains("No byte elements found in item"))
  }

  @Test
  fun bytesAsDebuggersShowThem() {
    assertEquals(26, DebugBytes.parseByte("0x1a", "[0]"))
    assertEquals(26, DebugBytes.parseByte("0x1A '\\x1a'", "[0]"))
    assertEquals(26, DebugBytes.parseByte("26 '\\x1a'", "[0]"))
    assertEquals(26, DebugBytes.parseByte("(byte)26", "[0]"))
    assertThrows(DebugException::class.java) { DebugBytes.parseByte("300", "[0]") }
    assertThrows(DebugException::class.java) { DebugBytes.parseByte("'a'", "[0]") }
  }

  @Test
  fun byteTypesOfJavaScriptAndPythonGetTheLink() {
    for (type in listOf("Uint8Array", "Uint8Array(16)", "Uint8Array(3) [1, 2, 3]", "Buffer(3)", "ArrayBuffer", "{ArrayBuffer}", "DataView"))
      assertTrue(type, DebuggerBytes.isByteType(type, DebugLanguage.JavaScript))
    for (type in listOf(null, "", "Array", "Array(3)", "Int32Array", "\"Buffer\"", "string", "Object"))
      assertFalse(type.toString(), DebuggerBytes.isByteType(type, DebugLanguage.JavaScript))
    for (type in listOf("bytes", "bytearray", "memoryview", "BytesIO", "io.BytesIO", "bytes: 16"))
      assertTrue(type, DebuggerBytes.isByteType(type, DebugLanguage.Python))
    for (type in listOf(null, "str", "list", "int", "b'\\x81'", "'bytes'", "StringIO"))
      assertFalse(type.toString(), DebuggerBytes.isByteType(type, DebugLanguage.Python))
    // .NET (and other languages) keep their rule: a class named Buffer is not bytes there
    assertFalse(DebuggerBytes.isByteType("MyApp.Buffer"))
    assertTrue(DebuggerBytes.isByteType("byte[]", DebugLanguage.Other))
  }
}
