using System;
using System.Runtime.CompilerServices;
using System.Text;
#if NET8_0_OR_GREATER
using System.Buffers;
#endif

namespace LsMsgPack.Meta
{
  /// <summary>
  /// Decoding strs as <see cref="Encoding.GetString(byte[], int, int)"/> does (the same chars, replacements and errors), faster for UTF-8 on net8.0: shared by both serializers and the
  /// stream reader. In every build with the same signatures, so LsMsgPackDebug (.NET Standard only) gets the net8.0 code where .NET 8 or later loads Core's net8.0 build.
  /// </summary>
  internal static class Utf8Text
  {
    /// <summary>
    /// Any text in any encoding: UTF-8 that is all ASCII as <see cref="Encoding.Latin1"/> (it widens the bytes without validating them again: <c>UTF8Encoding.GetString</c> takes 30-40% longer),
    /// other UTF-8 by <see cref="DecodeUtf8"/>, other encodings by <c>GetString</c>.
    /// </summary>
    internal static string Decode(Encoding encoding, byte[] buffer, int offset, int length)
    {
#if NET8_0_OR_GREATER
      if (IsUtf8(encoding))
      {
        if (Ascii.IsValid(new ReadOnlySpan<byte>(buffer, offset, length)))
          return Encoding.Latin1.GetString(buffer, offset, length);
        return DecodeUtf8(encoding, buffer, offset, length);
      }
#endif
      return encoding.GetString(buffer, offset, length);
    }

    /// <summary>
    /// Text in a <see cref="UTF8Encoding"/> that is not all ASCII (the caller checked; ASCII is decoded right too, only slower than by Latin-1). On net8.0 decoded into a buffer, then
    /// copied into the string: <c>GetString</c> counts the chars in a pass of its own before it decodes them (.NET 8 and 10: 11-40 bytes 0.75-0.85x the time, 150 bytes and more
    /// 0.55-0.7x; Latin, Cyrillic and Japanese text). The buffer holds <see cref="Encoding.GetMaxCharCount"/> chars (one per byte and one more, times what the decoder's fallback
    /// can make of a byte): on the stack up to <see cref="MaxStackChars"/>, from the pool up to <see cref="MaxPooledChars"/>, longer ones by <c>GetString</c> (not kept in the pool).
    /// </summary>
    internal static string DecodeUtf8(Encoding encoding, byte[] buffer, int offset, int length)
    {
#if NET8_0_OR_GREATER
      int max = encoding.GetMaxCharCount(length);
      if (max <= MaxStackChars)
        return DecodeOnStack(encoding, buffer, offset, length);
      if (max <= MaxPooledChars)
      {
        char[] chars = ArrayPool<char>.Shared.Rent(max); // not returned when the decoder throws: then the pool makes another
        int count = encoding.GetChars(buffer, offset, length, chars, 0);
        string value = new string(chars, 0, count);
        ArrayPool<char>.Shared.Return(chars);
        return value;
      }
#endif
      return encoding.GetString(buffer, offset, length);
    }

#if NET8_0_OR_GREATER
    /// <summary>
    /// Short text is decoded on the stack (renting from the pool costs ~25 ns), not zeroed first (2-4 ns per string). Apart: the <c>stackalloc</c> gives a method a stack cookie and a larger frame.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining), SkipLocalsInit]
    private static string DecodeOnStack(Encoding encoding, byte[] buffer, int offset, int length)
    {
      Span<char> chars = stackalloc char[MaxStackChars];
      int count = encoding.GetChars(new ReadOnlySpan<byte>(buffer, offset, length), chars);
      return new string(chars.Slice(0, count));
    }

    private const int MaxStackChars = 256;
    private const int MaxPooledChars = 1 << 20;

    private static Encoding _utf8; // the encoding that was found to be UTF-8 (the type check is a call)

    private static bool IsUtf8(Encoding encoding)
    {
      if (ReferenceEquals(encoding, _utf8))
        return true;
      if (!(encoding is UTF8Encoding))
        return false;
      _utf8 = encoding;
      return true;
    }
#endif
  }
}
