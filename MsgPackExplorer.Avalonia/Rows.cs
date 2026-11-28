using System;
using System.Collections;
using System.Collections.Generic;

namespace MsgPackExplorerAvalonia
{
  /// <summary>
  /// A row of the hex view (<see cref="HexLayout.Row"/>): 16 bytes or a skipped part. Rows are equal by their number, the list creates them when asked.
  /// </summary>
  public sealed class HexLine : IEquatable<HexLine>
  {
    public int Index;

    /// <summary>
    /// Per character of the row the offset in the data of what it shows, -1 for the offset column and spaces (set when the row is filled).
    /// </summary>
    public long[] CharOffsets;

    public bool Equals(HexLine other)
    {
      return other != null && other.Index == Index;
    }

    public override bool Equals(object obj)
    {
      return Equals(obj as HexLine);
    }

    public override int GetHashCode()
    {
      return Index;
    }
  }

  /// <summary>
  /// The rows of the hex view without a list of them: 256 MiB of data would be 16 million rows. The ListBox only asks for the rows it shows
  /// (an IList: Avalonia's ItemsSourceView copies anything else into a list).
  /// </summary>
  public sealed class HexRows : IList, IReadOnlyList<HexLine>
  {
    public HexRows(int count)
    {
      Count = count;
    }

    public int Count { get; }

    public HexLine this[int index]
    {
      get
      {
        if ((uint)index >= (uint)Count)
          throw new ArgumentOutOfRangeException(nameof(index));
        return new HexLine() { Index = index };
      }
    }

    object IList.this[int index]
    {
      get { return this[index]; }
      set { throw new NotSupportedException(); }
    }

    public int IndexOf(object value)
    {
      return value is HexLine line && line.Index >= 0 && line.Index < Count ? line.Index : -1;
    }

    public bool Contains(object value)
    {
      return IndexOf(value) >= 0;
    }

    public IEnumerator<HexLine> GetEnumerator()
    {
      for (int i = 0; i < Count; i++)
        yield return new HexLine() { Index = i };
    }

    IEnumerator IEnumerable.GetEnumerator()
    {
      return GetEnumerator();
    }

    public void CopyTo(Array array, int index)
    {
      for (int i = 0; i < Count; i++)
        array.SetValue(this[i], index + i);
    }

    public bool IsReadOnly { get { return true; } }
    public bool IsFixedSize { get { return true; } }
    public bool IsSynchronized { get { return false; } }
    public object SyncRoot { get { return this; } }

    public int Add(object value) { throw new NotSupportedException(); }
    public void Clear() { throw new NotSupportedException(); }
    public void Insert(int index, object value) { throw new NotSupportedException(); }
    public void Remove(object value) { throw new NotSupportedException(); }
    public void RemoveAt(int index) { throw new NotSupportedException(); }
  }
}
