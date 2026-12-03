using System.Text;

namespace LsMsgPackDebug
{
  /// <summary>
  /// Reading short strings without a byte[] per string, and the same text for the same bytes: map keys and repeated values (property names,
  /// currencies, codes) would be a sixth of the item tree of data with property names, and a byte[] per string only garbage.
  /// Per thread, so readers on several threads (and settings shared by them) do not share the buffer.
  /// </summary>
  internal static class ShortStrings
  {
    /// <summary>
    /// Strings up to this many bytes are read through the buffer.
    /// </summary>
    public const int MaxBufferedBytes = 256;

    /// <summary>
    /// Strings up to this many bytes share their text.
    /// </summary>
    private const int MaxSharedBytes = 32;

    private const int Slots = 1024; // a power of 2

    [System.ThreadStatic]
    private static byte[] _buffer;

    [System.ThreadStatic]
    private static byte[][] _bytes;

    [System.ThreadStatic]
    private static string[] _texts;

    [System.ThreadStatic]
    private static Encoding _encoding;

    /// <summary>
    /// The buffer of this thread (<see cref="MaxBufferedBytes"/>) to read a string into before <see cref="Decode"/>.
    /// </summary>
    public static byte[] Buffer
    {
      get { return _buffer ?? (_buffer = new byte[MaxBufferedBytes]); }
    }

    /// <summary>
    /// The text of the first <paramref name="count"/> bytes of the <see cref="Buffer"/>: the one decoded before for the same bytes (and encoding) when it was short and is still kept.
    /// </summary>
    public static string Decode(byte[] buffer, int count, Encoding encoding)
    {
      if (count == 0)
        return string.Empty;
      if (count > MaxSharedBytes)
        return LsMsgPack.Meta.Utf8Text.Decode(encoding, buffer, 0, count);

      if (!ReferenceEquals(encoding, _encoding) || _texts is null)
      {
        _bytes = new byte[Slots][];
        _texts = new string[Slots];
        _encoding = encoding;
      }

      uint hash = 2166136261; // FNV-1a
      for (int t = 0; t < count; t++)
        hash = (hash ^ buffer[t]) * 16777619;
      int slot = (int)(hash & (Slots - 1));

      byte[] known = _bytes[slot];
      if (known != null && known.Length == count)
      {
        int t = 0;
        while (t < count && known[t] == buffer[t])
          t++;
        if (t == count)
          return _texts[slot];
      }

      string text = LsMsgPack.Meta.Utf8Text.Decode(encoding, buffer, 0, count);
      byte[] copy = new byte[count];
      System.Buffer.BlockCopy(buffer, 0, copy, 0, count);
      _bytes[slot] = copy;
      _texts[slot] = text;
      return text;
    }
  }
}
