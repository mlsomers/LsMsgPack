using LsMsgPackDebug;
using System;

namespace MsgPackExplorerAvalonia
{
  /// <summary>
  /// Places the rows of the hex view: 16 bytes per row, one row for each part of the data that is not in memory (the middle of a value too large for practical debugging, the rest of a file beyond what is kept).
  /// A port of the VS Code explorer's hexLayout.js. "Offset" is a position in the data, "index" one in the bytes that were kept (<see cref="LsMsgPackInspector.LoadResult.HexBytes"/>).
  /// </summary>
  public sealed class HexLayout
  {
    private readonly SkippedRange[] _skipped;
    private readonly int[] _indexes; // per skipped part: the index of the byte after it
    private readonly int[] _skipRows; // per skipped part: its row
    private readonly long[] _passed; // per skipped part: the bytes left out up to and including it

    /// <param name="count">The bytes that were kept</param>
    /// <param name="skipped">What was left out, in the order of the data without overlaps</param>
    public HexLayout(int count, SkippedRange[] skipped)
    {
      Count = count;
      _skipped = skipped ?? new SkippedRange[0];
      _indexes = new int[_skipped.Length];
      _skipRows = new int[_skipped.Length];
      _passed = new long[_skipped.Length];
      long passed = 0;
      int row = 0;
      int previous = 0;
      for (int t = 0; t < _skipped.Length; t++)
      {
        int index = (int)(_skipped[t].Offset - passed);
        row += (index - previous + 15) / 16;
        _indexes[t] = index;
        _skipRows[t] = row;
        row++;
        previous = index;
        passed += _skipped[t].Length;
        _passed[t] = passed;
      }
      Rows = row + (count - previous + 15) / 16;
    }

    public int Count { get; }
    public int Rows { get; }

    public SkippedRange Skipped(int part)
    {
      return _skipped[part];
    }

    /// <summary>
    /// The last position in a sorted array at or before the value, -1 when there is none.
    /// </summary>
    private static int LastAtOrBefore(int[] sorted, int value)
    {
      int low = 0;
      int high = sorted.Length;
      while (low < high)
      {
        int middle = (low + high) >> 1;
        if (sorted[middle] <= value)
          low = middle + 1;
        else
          high = middle;
      }
      return low - 1;
    }

    /// <summary>
    /// The index of a byte of the data, a skipped byte gets the index of the next byte that was kept.
    /// </summary>
    public int ToIndex(long offset)
    {
      int low = 0;
      int high = _skipped.Length;
      while (low < high) // the first part that ends after the offset
      {
        int middle = (low + high) >> 1;
        if (_skipped[middle].Offset + _skipped[middle].Length <= offset)
          low = middle + 1;
        else
          high = middle;
      }
      long index = low < _skipped.Length && offset >= _skipped[low].Offset
        ? _indexes[low]
        : offset - (low == 0 ? 0 : _passed[low - 1]);
      return (int)Math.Max(0, Math.Min(index, Count));
    }

    /// <summary>
    /// The offset in the data of a byte that was kept.
    /// </summary>
    public long ToOffset(int index)
    {
      int part = LastAtOrBefore(_indexes, index);
      return index + (part < 0 ? 0 : _passed[part]);
    }

    /// <summary>
    /// What a row shows: a skipped part (its number, -1 for bytes), or the index of its first byte and the number of bytes.
    /// </summary>
    public (int Skip, int Start, int Count) Row(int row)
    {
      int part = LastAtOrBefore(_skipRows, row);
      if (part >= 0 && _skipRows[part] == row)
        return (part, 0, 0);
      int first = part < 0 ? 0 : _indexes[part];
      int start = first + 16 * (row - (part < 0 ? 0 : _skipRows[part] + 1));
      int end = part + 1 < _indexes.Length ? _indexes[part + 1] : Count;
      return (-1, start, Math.Min(16, end - start));
    }

    /// <summary>
    /// The row of a byte that was kept, the last row when there is no such byte.
    /// </summary>
    public int RowOf(int index)
    {
      if (index >= Count)
        return Math.Max(0, Rows - 1);
      int part = LastAtOrBefore(_indexes, index);
      int first = part < 0 ? 0 : _indexes[part];
      return (part < 0 ? 0 : _skipRows[part] + 1) + (index - first) / 16;
    }

    /// <summary>
    /// The row of a skipped part.
    /// </summary>
    public int RowOfSkipped(int part)
    {
      return _skipRows[part];
    }
  }
}
