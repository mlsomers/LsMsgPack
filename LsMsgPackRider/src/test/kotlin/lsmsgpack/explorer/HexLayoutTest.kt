package lsmsgpack.explorer

import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

/** The rows of the hex view: the same cases as the VS Code extension's test/hexLayout.test.js. */
class HexLayoutTest {
  private fun skipped(vararg ranges: Pair<Long, Long>): List<SkippedRange> = ranges.map { SkippedRange(it.first, it.second) }

  @Test
  fun withoutSkippedBytes16PerRow() {
    val layout = HexLayout(40, emptyList())
    assertEquals(3, layout.rows)
    assertEquals(HexLayout.Row(-1, 0, 16), layout.row(0))
    assertEquals(HexLayout.Row(-1, 32, 8), layout.row(2))
    assertEquals(39, layout.toIndex(39))
    assertEquals(39L, layout.toOffset(39))
    assertEquals(1, layout.rowOf(16))
    assertEquals(0, HexLayout(0, emptyList()).rows)
    assertEquals(0, HexLayout(0, emptyList()).rowOf(0))
  }

  @Test
  fun aRowOfDotsForSkippedBytesTheBytesAfterItStartANewRow() {
    // 5 header bytes + 100 kept, 3 GB skipped, 100 kept + 1
    val layout = HexLayout(206, skipped(105L to 2999999800L))
    assertEquals(7 + 1 + 7, layout.rows)
    assertEquals(HexLayout.Row(-1, 96, 9), layout.row(6))
    assertEquals(HexLayout.Row(0, 0, 0), layout.row(7))
    assertEquals(HexLayout.Row(-1, 105, 16), layout.row(8))
    assertEquals(HexLayout.Row(-1, 201, 5), layout.row(14))

    assertEquals(104, layout.toIndex(104))
    assertEquals("a skipped byte: the next that was kept", 105, layout.toIndex(105))
    assertEquals(105, layout.toIndex(1500000000))
    assertEquals(105, layout.toIndex(105 + 2999999800))
    assertEquals(205, layout.toIndex(105 + 2999999800 + 100))
    assertEquals(206, layout.toIndex(9_000_000_000))

    assertEquals(104L, layout.toOffset(104))
    assertEquals(105 + 2999999800, layout.toOffset(105))
    assertEquals(205 + 2999999800, layout.toOffset(205))

    assertEquals(6, layout.rowOf(104))
    assertEquals(8, layout.rowOf(105))
    assertEquals(14, layout.rowOf(205))
    assertEquals("beyond the bytes: the last row", 14, layout.rowOf(206))
    assertEquals(0, layout.skippedAt(105))
    assertEquals(-1, layout.skippedAt(104))
    assertEquals(-1, layout.skippedAt(105 + 2999999800))
  }

  @Test
  fun dotsAtTheVeryEndAndSeveralParts() {
    val end = HexLayout(32, skipped(32L to 1000L))
    assertEquals(3, end.rows)
    assertEquals(HexLayout.Row(0, 0, 0), end.row(2))
    assertEquals(2, end.rowOf(32))

    val several = HexLayout(30, skipped(10L to 100L, 120L to 50L))
    assertEquals(5, several.rows)
    assertEquals(HexLayout.Row(-1, 0, 10), several.row(0))
    assertEquals(HexLayout.Row(0, 0, 0), several.row(1))
    assertEquals(HexLayout.Row(-1, 10, 10), several.row(2))
    assertEquals(HexLayout.Row(1, 0, 0), several.row(3))
    assertEquals(HexLayout.Row(-1, 20, 10), several.row(4))
    assertEquals(110L, several.toOffset(10))
    assertEquals(170L, several.toOffset(20))
    assertEquals(15, several.toIndex(115))
    assertEquals(25, several.toIndex(175))
  }

  @Test
  fun offsetsAndIndexesConvertBackEveryRowHoldsWhatItSays() {
    val parts = skipped(17L to 3L, 40L to 1000L, 1050L to 7L)
    val count = 1100 - 3 - 1000 - 7
    val layout = HexLayout(count, parts)
    var index = 0
    for (row in 0 until layout.rows) {
      val place = layout.row(row)
      if (place.skip >= 0)
        continue
      assertEquals(index, place.start)
      assertTrue(place.count in 1..16)
      for (t in 0 until place.count) {
        assertEquals(row, layout.rowOf(index))
        val offset = layout.toOffset(index)
        assertEquals("the bytes of a row follow each other", layout.toOffset(place.start) + t, offset)
        assertEquals(index, layout.toIndex(offset))
        index++
      }
    }
    assertEquals(count, index)
  }

  @Test
  fun rolesOfTheBytes() {
    // An array of 2 (fixarray: 1 type byte), a str 8 of 3 (type + length byte) and a positive fixint, 2 bytes after the root
    val items = listOf(
      ItemModel(id = 0, parent = -1, kind = "array", offset = 0, length = 7, typeBytes = 1),
      ItemModel(id = 1, parent = 0, kind = "str", offset = 1, length = 5, typeBytes = 1, lengthBytes = 1),
      ItemModel(id = 2, parent = 0, kind = "int", offset = 6, length = 1, typeBytes = 1))
    val roles = RoleMap(items)
    assertEquals(RoleMap.Type, roles.roleAt(0))
    assertEquals(RoleMap.Type, roles.roleAt(1))
    assertEquals(RoleMap.Length, roles.roleAt(2))
    assertEquals(RoleMap.Content, roles.roleAt(3))
    assertEquals(RoleMap.Content, roles.roleAt(5))
    assertEquals(RoleMap.Type, roles.roleAt(6))
    assertEquals(RoleMap.Outside, roles.roleAt(7))
    assertEquals(RoleMap.Outside, roles.roleAt(-1))
    // The end of a value of unknown length (0xC1 0xC0)
    val stream = RoleMap(listOf(ItemModel(id = 0, kind = "array", offset = 0, length = 6, typeBytes = 2, endBytes = 2)))
    assertEquals(RoleMap.Type, stream.roleAt(1))
    assertEquals(RoleMap.Content, stream.roleAt(2))
    assertEquals(RoleMap.Type, stream.roleAt(4))
    assertEquals(RoleMap.Type, stream.roleAt(5))
  }

  @Test
  fun rowsOfAnotherWidth() {
    // 32 bytes per row: the row of dots, the bytes after it start a new row
    val layout = HexLayout(100, skipped(40L to 1000L), 32)
    assertEquals(2 + 1 + 2, layout.rows)
    assertEquals(HexLayout.Row(-1, 32, 8), layout.row(1))
    assertEquals(HexLayout.Row(0, 0, 0), layout.row(2))
    assertEquals(HexLayout.Row(-1, 72, 28), layout.row(4))
    assertEquals(4, layout.rowOf(72))
    assertEquals(1072L, layout.toOffset(72))
  }

  @Test
  fun bytesPerRowForTheWidth() {
    // 4 digits of the offset: 8 bytes with the offset and the text take 39 characters, 16 take 72, 32 take 138; 8 bytes in hex alone 23
    assertEquals(16 to true, HexView.fit(72, 4))
    assertEquals(8 to true, HexView.fit(71, 4))
    assertEquals(32 to true, HexView.fit(138, 4))
    assertEquals(8 to true, HexView.fit(39, 4))
    assertEquals("narrower: only the bytes", 8 to false, HexView.fit(38, 4))
    assertEquals(4 to false, HexView.fit(22, 4))
    assertEquals(2 to false, HexView.fit(5, 4))
    assertEquals(1 to false, HexView.fit(0, 4))
    assertEquals(72, HexView.columnsOf(16, true, 4))
  }
}
