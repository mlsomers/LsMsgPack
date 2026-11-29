package lsmsgpack.explorer

/**
 * Places the rows of the hex view: [perRow] bytes per row (16 as in the other explorers, or what fits the width), one row for each part of the data that is not kept (the middle of a value too large for practical debugging, the rest of a file beyond 256 MiB).
 * A port of the VS Code explorer's hexLayout.js (and the cross-platform explorer's HexLayout.cs). "Offset" is a position in the data, "index" one in the bytes that were kept.
 *
 * @param count The bytes that were kept
 * @param skipped What was left out, in the order of the data without overlaps
 * @param perRow The bytes of a row
 */
class HexLayout(val count: Int, skipped: List<SkippedRange>, val perRow: Int = 16) {
  private val skipped: Array<SkippedRange> = skipped.toTypedArray()
  private val indexes = IntArray(this.skipped.size) // per skipped part: the index of the byte after it
  private val skipRows = IntArray(this.skipped.size) // per skipped part: its row
  private val passed = LongArray(this.skipped.size) // per skipped part: the bytes left out up to and including it

  val rows: Int

  init {
    var left = 0L
    var row = 0
    var previous = 0
    for (t in this.skipped.indices) {
      val index = (this.skipped[t].offset - left).toInt()
      row += (index - previous + perRow - 1) / perRow
      indexes[t] = index
      skipRows[t] = row
      row++
      previous = index
      left += this.skipped[t].length
      passed[t] = left
    }
    rows = row + (count - previous + perRow - 1) / perRow
  }

  /** What a row shows: a skipped part ([skip] its number), or [count] bytes from the index [start]. */
  data class Row(val skip: Int, val start: Int, val count: Int)

  fun skipped(part: Int): SkippedRange = skipped[part]

  /** The index of a byte of the data, a skipped byte gets the index of the next byte that was kept. */
  fun toIndex(offset: Long): Int {
    var low = 0
    var high = skipped.size
    while (low < high) { // the first part that ends after the offset
      val middle = (low + high) ushr 1
      if (skipped[middle].offset + skipped[middle].length <= offset)
        low = middle + 1
      else
        high = middle
    }
    val index = if (low < skipped.size && offset >= skipped[low].offset) indexes[low].toLong() else offset - (if (low == 0) 0 else passed[low - 1])
    return index.coerceIn(0, count.toLong()).toInt()
  }

  /** The offset in the data of a byte that was kept. */
  fun toOffset(index: Int): Long {
    val part = lastAtOrBefore(indexes, index)
    return index + (if (part < 0) 0 else passed[part])
  }

  fun row(row: Int): Row {
    val part = lastAtOrBefore(skipRows, row)
    if (part >= 0 && skipRows[part] == row)
      return Row(part, 0, 0)
    val first = if (part < 0) 0 else indexes[part]
    val start = first + perRow * (row - (if (part < 0) 0 else skipRows[part] + 1))
    val end = if (part + 1 < indexes.size) indexes[part + 1] else count
    return Row(-1, start, minOf(perRow, end - start))
  }

  /** The row of a byte that was kept, the last row when there is no such byte. */
  fun rowOf(index: Int): Int {
    if (index >= count)
      return maxOf(0, rows - 1)
    val part = lastAtOrBefore(indexes, index)
    val first = if (part < 0) 0 else indexes[part]
    return (if (part < 0) 0 else skipRows[part] + 1) + (index - first) / perRow
  }

  /** The row of a skipped part. */
  fun rowOfSkipped(part: Int): Int = skipRows[part]

  /** The skipped part holding an offset, -1 for none. */
  fun skippedAt(offset: Long): Int {
    for (t in skipped.indices) {
      if (offset < skipped[t].offset)
        return -1
      if (offset < skipped[t].offset + skipped[t].length)
        return t
    }
    return -1
  }

  companion object {
    /** The last position in a sorted array at or before the value, -1 when there is none. */
    private fun lastAtOrBefore(sorted: IntArray, value: Int): Int {
      var low = 0
      var high = sorted.size
      while (low < high) {
        val middle = (low + high) ushr 1
        if (sorted[middle] <= value)
          low = middle + 1
        else
          high = middle
      }
      return low - 1
    }
  }
}
