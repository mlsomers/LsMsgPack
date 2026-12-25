using System;
using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace LsMsgPack.IO
{
  /// <summary>
  /// The encodings of <see cref="MsgPackWriter"/> for values of a known maximum size, on a buffer and a position in locals: consecutive numbers of an object reserve their space once
  /// (<see cref="MsgPackWriter.Ensure"/> for the sum of the maximum sizes) and store the position once, instead of a call, a size test and a load and store of the position per value.
  /// <para>The caller reserved the space. Each method returns the position after the value.</para>
  /// <para>Public for the code of the source generator (see LsMsgPack.LsMsgPackContext): may change between releases.</para>
  /// </summary>
  /// <remarks>
  /// <c>compact</c> (<see cref="MsgPackOptions.DynamicallyCompact"/>) and <c>little</c> (the byte order on the wire) are constants in the writers compiled at runtime, so their tests go;
  /// the generated code reads them once per object.
  /// </remarks>
  [EditorBrowsable(EditorBrowsableState.Never)]
  public static class MsgPackRun
  {
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Nil(byte[] b, int at)
    {
      b[at] = 0xC0;
      return at + 1;
    }

    /// <summary>
    /// The header of an array of a constant number of items, below 16.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int ShortArray(byte[] b, int at, int count)
    {
      b[at] = (byte)(0x90 | count);
      return at + 1;
    }

    /// <summary>
    /// The header of a map, at the byte left free for it, when its entries (below 16) are counted.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void PatchShortMap(byte[] b, int header, int count)
    {
      b[header] = (byte)(0x80 | count);
    }

    /// <summary>
    /// Up to 8 bytes of a key, always stored as 8: the caller reserved that much after the last value.
    /// </summary>
    /// <param name="block">In the byte order of the machine</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Block(byte[] b, int at, ulong block, int length)
    {
      Unsafe.WriteUnaligned(ref b[at], block);
      return at + length;
    }

    /// <summary>
    /// A key of one byte: the index of a property in the indexed schema, below 128.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int IndexKey(byte[] b, int at, byte key)
    {
      b[at] = key;
      return at + 1;
    }

    /// <summary>
    /// The bytes of the keys of a run of map entries, to reserve their space.
    /// </summary>
    public static int KeysLength(byte[][] keys, int from, int to)
    {
      int length = 0;
      for (int t = to - 1; t >= from; t--)
        length += keys[t].Length;
      return length;
    }

    /// <summary>
    /// The bytes of an encoded key, see <see cref="MsgPackWriter.Raw(byte[])"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Key(byte[] b, int at, byte[] key)
    {
      if (key.Length != 1)
        return LongerKey(b, at, key);
      b[at] = key[0]; // an index into the schema
      return at + 1;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int LongerKey(byte[] b, int at, byte[] key)
    {
      int count = key.Length;
      if (count > 16 || count < 4)
      {
        for (int t = 0; count < 4 && t < key.Length; t++)
          b[at + t] = key[t];
        if (count > 16)
          new ReadOnlySpan<byte>(key).CopyTo(new Span<byte>(b, at, count));
        return at + count;
      }
      ref byte to = ref b[at];
      ref byte from = ref key[0];
      if (count >= 8)
      {
        ulong first = Unsafe.ReadUnaligned<ulong>(ref from);
        ulong last = Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref from, count - 8));
        Unsafe.WriteUnaligned(ref to, first);
        Unsafe.WriteUnaligned(ref Unsafe.Add(ref to, count - 8), last);
      }
      else
      {
        uint first = Unsafe.ReadUnaligned<uint>(ref from);
        uint last = Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref from, count - 4));
        Unsafe.WriteUnaligned(ref to, first);
        Unsafe.WriteUnaligned(ref Unsafe.Add(ref to, count - 4), last);
      }
      return at + count;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Bool(byte[] b, int at, bool value)
    {
      b[at] = value ? (byte)0xC3 : (byte)0xC2;
      return at + 1;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Single(byte[] b, int at, float value, bool little)
    {
#if NET8_0_OR_GREATER
      return Coded32(b, at, 0xCA, BitConverter.SingleToUInt32Bits(value), little);
#else
      return Coded32(b, at, 0xCA, Unsafe.As<float, uint>(ref value), little);
#endif
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Double(byte[] b, int at, double value, bool little)
    {
      return Coded64(b, at, 0xCB, (ulong)BitConverter.DoubleToInt64Bits(value), little);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int SByte(byte[] b, int at, sbyte value, bool compact, bool little)
    {
      if (compact || (value >= -32 && value <= 31))
        return CompactSigned(b, at, value, little);
      ref byte to = ref b[at];
      to = 0xD0;
      Unsafe.Add(ref to, 1) = (byte)value;
      return at + 2;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Int16(byte[] b, int at, short value, bool compact, bool little)
    {
      return compact ? CompactSigned(b, at, value, little) : Coded16(b, at, 0xD1, (ushort)value, little);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Int32(byte[] b, int at, int value, bool compact, bool little)
    {
      return compact ? CompactSigned(b, at, value, little) : Coded32(b, at, 0xD2, (uint)value, little);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Int64(byte[] b, int at, long value, bool compact, bool little)
    {
      return compact ? CompactSigned(b, at, value, little) : Coded64(b, at, 0xD3, (ulong)value, little);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int UInt8(byte[] b, int at, byte value)
    {
      ref byte to = ref b[at];
      if (value <= 0x7F)
      {
        to = value;
        return at + 1;
      }
      to = 0xCC;
      Unsafe.Add(ref to, 1) = value;
      return at + 2;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int UInt16(byte[] b, int at, ushort value, bool compact, bool little)
    {
      return compact ? CompactUnsigned(b, at, value, little) : Coded16(b, at, 0xCD, value, little);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int UInt32(byte[] b, int at, uint value, bool compact, bool little)
    {
      return compact ? CompactUnsigned(b, at, value, little) : Coded32(b, at, 0xCE, value, little);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int UInt64(byte[] b, int at, ulong value, bool compact, bool little)
    {
      return compact ? CompactUnsigned(b, at, value, little) : Coded64(b, at, 0xCF, value, little);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int CompactSigned(byte[] b, int at, long value, bool little)
    {
      if ((ulong)value > 0x7F)
        return value > 0 ? LongerUnsigned(b, at, (ulong)value, little) : Negative(b, at, value, little);
      b[at] = (byte)value;
      return at + 1;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int CompactUnsigned(byte[] b, int at, ulong value, bool little)
    {
      if (value > 0x7F)
        return LongerUnsigned(b, at, value, little);
      b[at] = (byte)value;
      return at + 1;
    }

    /// <summary>
    /// Above the fixints (apart: a call for these, but the code of a class stays small).
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int LongerUnsigned(byte[] b, int at, ulong value, bool little)
    {
      if (value <= 0xFF)
      {
        ref byte to = ref b[at];
        to = 0xCC;
        Unsafe.Add(ref to, 1) = (byte)value;
        return at + 2;
      }
      if (value <= 0xFFFF)
        return Coded16(b, at, 0xCD, (ushort)value, little);
      if (value <= 0xFFFFFFFF)
        return Coded32(b, at, 0xCE, (uint)value, little);
      return Coded64(b, at, 0xCF, value, little);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Negative(byte[] b, int at, long value, bool little)
    {
      ref byte to = ref b[at];
      if (value >= -32)
      {
        to = (byte)value; // negative fixint
        return at + 1;
      }
      if (value >= sbyte.MinValue)
      {
        to = 0xD0;
        Unsafe.Add(ref to, 1) = (byte)value;
        return at + 2;
      }
      if (value >= short.MinValue)
        return Coded16(b, at, 0xD1, (ushort)value, little);
      if (value >= int.MinValue)
        return Coded32(b, at, 0xD2, (uint)value, little);
      return Coded64(b, at, 0xD3, (ulong)value, little);
    }

    // A format byte and the bits in the wire byte order

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Coded16(byte[] b, int at, byte code, ushort value, bool little)
    {
      ref byte to = ref b[at];
      to = code;
      Unsafe.WriteUnaligned(ref Unsafe.Add(ref to, 1), little == BitConverter.IsLittleEndian ? value : BinaryPrimitives.ReverseEndianness(value));
      return at + 3;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Coded32(byte[] b, int at, byte code, uint value, bool little)
    {
      ref byte to = ref b[at];
      to = code;
      Unsafe.WriteUnaligned(ref Unsafe.Add(ref to, 1), little == BitConverter.IsLittleEndian ? value : BinaryPrimitives.ReverseEndianness(value));
      return at + 5;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Coded64(byte[] b, int at, byte code, ulong value, bool little)
    {
      ref byte to = ref b[at];
      to = code;
      Unsafe.WriteUnaligned(ref Unsafe.Add(ref to, 1), little == BitConverter.IsLittleEndian ? value : BinaryPrimitives.ReverseEndianness(value));
      return at + 9;
    }
  }
}
