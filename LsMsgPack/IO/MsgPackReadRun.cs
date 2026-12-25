using System;
using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace LsMsgPack.IO
{
  /// <summary>
  /// The typed reads of <see cref="MsgPackReader"/> on a buffer, a position and the end of the data in locals: consecutive numbers of an object are read without a call and a load and store of the
  /// position per value (the counterpart of <see cref="MsgPackRun"/>).
  /// <para>Each method returns the position after the value, or -1 when the value is in another format or cut off: the caller stores the position (where the value starts) in the reader, whose
  /// readers read it (nil, other formats, conversions, the errors).</para>
  /// <para>Public for the code of the source generator (see LsMsgPack.LsMsgPackContext): may change between releases.</para>
  /// </summary>
  /// <remarks>
  /// <c>end</c> is <see cref="EndOf"/>, never past the buffer: a value is checked against it once and then read by reference. <c>little</c> (the byte order on the wire) is a constant in the readers
  /// compiled at runtime.
  /// </remarks>
  [EditorBrowsable(EditorBrowsableState.Never)]
  public static class MsgPackReadRun
  {
    /// <summary>
    /// The end of the data, within the buffer.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int EndOf(MsgPackReader r)
    {
      int end = r.End;
      return (uint)end <= (uint)r.Buf.Length ? end : r.Buf.Length;
    }

    /// <summary>
    /// Whether the value is a nil (at the end of the data the error <see cref="MsgPackReader.TryReadNil"/> gives).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsNil(byte[] b, int at, int end)
    {
      if (at >= end)
        throw MsgPackReader.EndOfData();
      return b[at] == 0xC0;
    }

    /// <summary>
    /// Whether the value starts with this byte (a nil, the header of an array of a constant number of items below 16).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool Is(byte[] b, int at, int end, byte code)
    {
      return at < end && b[at] == code;
    }

    /// <returns>The number of entries of a map with a header of one byte, -1 for anything else</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int ShortMap(byte[] b, int at, int end)
    {
      if (at >= end)
        return -1;
      int count = b[at] - 0x80;
      return (uint)count <= 0x0F ? count : -1;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Bool(byte[] b, int at, int end, out bool value)
    {
      if (at < end)
      {
        int c = b[at] - 0xC2;
        if ((uint)c <= 1)
        {
          value = c != 0;
          return at + 1;
        }
      }
      value = false;
      return -1;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Single(byte[] b, int at, int end, bool little, out float value)
    {
      if (end - at < 5 || b[at] != 0xCA)
      {
        value = 0;
        return -1;
      }
      uint bits = Bits32(ref Unsafe.Add(ref b[at], 1), little);
#if NET8_0_OR_GREATER
      value = BitConverter.UInt32BitsToSingle(bits);
#else
      value = Unsafe.As<uint, float>(ref bits);
#endif
      return at + 5;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Double(byte[] b, int at, int end, bool little, out double value)
    {
      if (end - at < 9 || b[at] != 0xCB)
      {
        value = 0;
        return -1;
      }
      value = BitConverter.Int64BitsToDouble((long)Bits64(ref Unsafe.Add(ref b[at], 1), little));
      return at + 9;
    }

    /// <summary>
    /// Any integer that fits a long (<see cref="MsgPackReader.TryReadInt64"/>).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Int64(byte[] b, int at, int end, bool little, out long value)
    {
      if (at < end)
      {
        byte c = b[at];
        if (c <= 0x7F)
        {
          value = c;
          return at + 1;
        }
      }
      int next = LongerInt64(b, at, end, little, out long longer); // a local of its own: the address of the caller's would keep it out of the registers
      value = longer;
      return next;
    }

    /// <summary>
    /// Any non-negative integer (<see cref="MsgPackReader.TryReadUInt64"/>).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int UInt64(byte[] b, int at, int end, bool little, out ulong value)
    {
      if (end - at >= 9 && b[at] == 0xCF)
      {
        value = Bits64(ref Unsafe.Add(ref b[at], 1), little);
        return at + 9;
      }
      int next = Int64(b, at, end, little, out long signed);
      value = (ulong)signed;
      return signed >= 0 ? next : -1;
    }

    /// <summary>
    /// The formats other than a positive fixint (apart: a call for these, but the code of a class stays small).
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int LongerInt64(byte[] b, int at, int end, bool little, out long value)
    {
      value = 0;
      int left = end - at;
      if (left <= 0)
        return -1;
      ref byte format = ref b[at];
      ref byte bits = ref Unsafe.Add(ref format, 1);
      switch (format)
      {
        case 0xCC:
          if (left < 2) return -1;
          value = bits;
          return at + 2;
        case 0xCD:
          if (left < 3) return -1;
          value = Bits16(ref bits, little);
          return at + 3;
        case 0xCE:
          if (left < 5) return -1;
          value = Bits32(ref bits, little);
          return at + 5;
        case 0xCF:
          if (left < 9) return -1;
          value = (long)Bits64(ref bits, little);
          if (value >= 0) return at + 9;
          value = 0;
          return -1;
        case 0xD0:
          if (left < 2) return -1;
          value = (sbyte)bits;
          return at + 2;
        case 0xD1:
          if (left < 3) return -1;
          value = (short)Bits16(ref bits, little);
          return at + 3;
        case 0xD2:
          if (left < 5) return -1;
          value = (int)Bits32(ref bits, little);
          return at + 5;
        case 0xD3:
          if (left < 9) return -1;
          value = (long)Bits64(ref bits, little);
          return at + 9;
      }
      if (format < 0xE0)
        return -1;
      value = (sbyte)format; // negative fixint
      return at + 1;
    }

    /// <summary>
    /// Whether a key is at the position: <see cref="LsMsgPack.Generated.GeneratedIO.KeyIs"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool KeyIs(byte[] b, int at, int end, int length, ulong first, ulong second, ulong third, ulong last)
    {
      if (end - at < length)
        return false;
      ref byte key = ref b[at];
      if (length >= 8)
      {
        if (Word64(ref key) != first || Word64(ref Unsafe.Add(ref key, length - 8)) != last)
          return false;
        if (length > 16 && Word64(ref Unsafe.Add(ref key, 8)) != second)
          return false;
        return length <= 24 || Word64(ref Unsafe.Add(ref key, 16)) == third;
      }
      if (length >= 4)
        return Word32(ref key) == (uint)first && Word32(ref Unsafe.Add(ref key, length - 4)) == (uint)last;
      if (length >= 2)
        return Word16(ref key) == (ushort)first && Word16(ref Unsafe.Add(ref key, length - 2)) == (ushort)last;
      return key == (byte)first;
    }

    /// <summary>
    /// <see cref="KeyIs"/> for a key of more than 32 bytes.
    /// </summary>
    public static bool LongKeyIs(byte[] b, int at, int end, byte[] key)
    {
      return end - at >= key.Length && new ReadOnlySpan<byte>(b, at, key.Length).SequenceEqual(key);
    }

    // Little-endian whatever the machine's order, so the generator's constants mean the same everywhere (the JIT drops the test)
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong Word64(ref byte at)
    {
      return Bits64(ref at, true);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint Word32(ref byte at)
    {
      return Bits32(ref at, true);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ushort Word16(ref byte at)
    {
      return Bits16(ref at, true);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ushort Bits16(ref byte at, bool little)
    {
      ushort bits = Unsafe.ReadUnaligned<ushort>(ref at);
      return little == BitConverter.IsLittleEndian ? bits : BinaryPrimitives.ReverseEndianness(bits);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint Bits32(ref byte at, bool little)
    {
      uint bits = Unsafe.ReadUnaligned<uint>(ref at);
      return little == BitConverter.IsLittleEndian ? bits : BinaryPrimitives.ReverseEndianness(bits);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong Bits64(ref byte at, bool little)
    {
      ulong bits = Unsafe.ReadUnaligned<ulong>(ref at);
      return little == BitConverter.IsLittleEndian ? bits : BinaryPrimitives.ReverseEndianness(bits);
    }
  }
}
