using LsMsgPack;
using LsMsgPackDebug;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Collections.Generic;
using System.Globalization;

namespace LsMsgPackUnitTests
{
  /// <summary>
  /// The values LsMsgPack formats, parses and converts with its own code instead of the framework's (decimals as text, timestamps): many random values against the framework and LsMsgPack.
  /// </summary>
  [TestClass]
  public class LsValueFormatTests
  {
    private static readonly LsMsgPackSerializer AsText = new LsMsgPackSerializer(new LsMsgPackOptions { UseIndexedSchema = false, DecimalFormat = DecimalFormat.String, UseRegisteredContexts = false });
    private static readonly LsMsgPackSerializer Plain = new LsMsgPackSerializer(new LsMsgPackOptions { UseIndexedSchema = false, UseRegisteredContexts = false });

    private static IEnumerable<decimal> Decimals()
    {
      yield return 0m;
      yield return 0.0m;
      yield return -0.0m; // negative zero: the framework writes "0.0"
      yield return new decimal(0, 0, 0, true, 0);
      yield return 1m;
      yield return -1m;
      yield return 0.5m;
      yield return -0.05m;
      yield return 12.50m;
      yield return uint.MaxValue;
      yield return uint.MaxValue + 1m;
      yield return ulong.MaxValue;
      yield return ulong.MaxValue + 1m;
      yield return decimal.MaxValue;
      yield return decimal.MinValue;
      yield return 0.0000000000000000000000000001m;
      yield return new decimal(unchecked((int)uint.MaxValue), 0, 0, false, 28);
      yield return new decimal(unchecked((int)uint.MaxValue), 0, 0, true, 10);
      yield return new decimal(-1, -1, 0, false, 19);
      yield return new decimal(-1, -1, 0, true, 28);
      for (int scale = 0; scale <= 28; scale++) // every number of digits at every scale
      {
        ulong mantissa = 0;
        for (int digits = 1; digits <= 19; digits++)
        {
          mantissa = mantissa * 10 + (ulong)(digits % 10);
          yield return new decimal(unchecked((int)mantissa), unchecked((int)(mantissa >> 32)), 0, digits % 2 == 0, (byte)scale);
          ulong power = 1;
          for (int t = 1; t < digits; t++)
            power *= 10;
          yield return new decimal(unchecked((int)power), unchecked((int)(power >> 32)), 0, false, (byte)scale); // 1000...
          yield return new decimal(unchecked((int)(power * 10 - 1)), unchecked((int)((power * 10 - 1) >> 32)), 0, false, (byte)scale); // 999...
        }
      }
      Random random = new Random(20261110);
      for (int t = 0; t < 20000; t++)
      {
        int bits = random.Next(1, 97);
        int lo = bits >= 32 ? random.Next(int.MinValue, int.MaxValue) : random.Next(0, 1 << Math.Min(bits, 30));
        int mid = bits > 64 ? random.Next(int.MinValue, int.MaxValue) : bits > 32 ? random.Next(0, 1 << Math.Min(bits - 32, 30)) : 0;
        int hi = bits > 64 ? random.Next(0, 1 << Math.Min(bits - 64, 30)) : 0;
        yield return new decimal(lo, mid, hi, random.Next(2) == 0, (byte)random.Next(0, 29));
      }
    }

    /// <summary>
    /// DecimalFormat.String: the text is what decimal.ToString writes in the invariant culture (also from LsMsgPack's own formatter, for mantissas up to 64 bits), and reads back to the same value and scale.
    /// </summary>
    [TestMethod]
    public void DecimalsAsText_AsTheFrameworkFormatsAndParsesThem()
    {
      int count = 0;
      foreach (decimal value in Decimals())
      {
        count++;
        string expected = value.ToString(CultureInfo.InvariantCulture);
        byte[] data = AsText.Serialize(value);
        Assert.AreEqual(expected, Plain.Deserialize<string>(data), "written");
        decimal back = AsText.Deserialize<decimal>(data);
        CollectionAssert.AreEqual(decimal.GetBits(decimal.Parse(expected, CultureInfo.InvariantCulture)), decimal.GetBits(back), "read " + expected);
      }
      Assert.IsGreaterThan(20000, count);
    }

    /// <summary>
    /// Texts of other writers: read to what decimal.Parse gives (value and scale), by LsMsgPack's own parser or the framework's.
    /// </summary>
    [TestMethod]
    public void DecimalTexts_ReadAsTheFrameworkParsesThem()
    {
      List<string> texts = new List<string>
      {
        "0", "-0", "0.0", "-0.0", "00", "007", "00.50", "1.", ".5", "-.5", "+1", "+1.5", " 1", "1 ", " 1.5 ", "1e3", "1E-3", "1.5e2", "1,000", "1,000.5", "1.2.3", "--1", "-", ".", "", "1-", "0x10", "١٢",
        "1234567890123456789", "12345678901234567890", "123456789012345678901", "9999999999999999999", "18446744073709551615", "18446744073709551616", "-9223372036854775808",
        "0.1234567890123456789", "0.12345678901234567890", "1.000000000000000000", "1.0000000000000000000", "0.0000000000000000000000000001", "0.00000000000000000000000000001",
        "79228162514264337593543950335", "79228162514264337593543950336", "-79228162514264337593543950335", "1234567890.123456789", "123456789012.3456789", "1234567890123456789.0"
      };
      Random random = new Random(42);
      const string chars = "0123456789.-+ e,";
      for (int t = 0; t < 20000; t++)
      {
        int length = random.Next(1, 24);
        char[] text = new char[length];
        for (int u = 0; u < length; u++)
          text[u] = random.Next(10) < 8 ? (char)('0' + random.Next(10)) : chars[random.Next(chars.Length)]; // mostly digits
        if (random.Next(3) == 0 && length > 2)
          text[random.Next(1, length - 1)] = '.';
        texts.Add(new string(text));
      }

      int parsed = 0;
      foreach (string text in texts)
      {
        byte[] data = Plain.Serialize(text);
        bool valid = decimal.TryParse(text, NumberStyles.Number | NumberStyles.AllowExponent, CultureInfo.InvariantCulture, out decimal expected);
        decimal read;
        try
        {
          read = AsText.Deserialize<decimal>(data);
        }
        catch (Exception ex)
        {
          Assert.IsFalse(valid, $"\"{text}\" is {expected} but reading it threw {ex.GetType().Name}: {ex.Message}");
          continue;
        }
        if (!valid)
          continue; // LsMsgPack.Core's conversion takes some texts the styles above do not
        parsed++;
        CollectionAssert.AreEqual(decimal.GetBits(expected), decimal.GetBits(read), $"\"{text}\"");
      }
      Assert.IsGreaterThan(5000, parsed);
    }

    private static IEnumerable<DateTime> Moments()
    {
      DateTime epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
      yield return epoch;
      yield return epoch.AddTicks(-1);
      yield return epoch.AddTicks(1);
      yield return epoch.AddSeconds(-1);
      yield return epoch.AddSeconds(uint.MaxValue); // the last of the 32 bit format
      yield return epoch.AddSeconds(uint.MaxValue).AddTicks(1);
      yield return epoch.AddSeconds(uint.MaxValue + 1L);
      yield return epoch.AddSeconds((1L << 34) - 1); // the last second of the 64 bit format
      yield return epoch.AddSeconds((1L << 34) - 1).AddTicks(9999999);
      yield return epoch.AddSeconds(1L << 34);
      yield return DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Utc);
      yield return DateTime.SpecifyKind(DateTime.MaxValue, DateTimeKind.Utc);
      yield return new DateTime(2026, 7, 1, 12, 0, 0, DateTimeKind.Local);
      yield return new DateTime(2026, 1, 1, 12, 0, 0, 5, DateTimeKind.Unspecified);
      Random random = new Random(7);
      for (int t = 0; t < 20000; t++)
      {
        long ticks = (long)(random.NextDouble() * DateTime.MaxValue.Ticks);
        if (t % 3 == 0)
          ticks -= ticks % TimeSpan.TicksPerSecond; // whole seconds: the 32 bit format where it fits
        yield return new DateTime(ticks, t % 7 == 0 ? DateTimeKind.Local : DateTimeKind.Utc);
      }
    }

    /// <summary>
    /// Timestamps: the bytes LsMsgPack writes and the values it reads, for every ReadDateTimeKind (LsMsgPack calculates the 32 and 64 bit formats in ticks).
    /// </summary>
    [TestMethod]
    public void Timestamps_AsLsMsgPackWritesAndReadsThem()
    {
      foreach (EndianAction endian in new[] { EndianAction.SwapIfCurrentSystemIsLittleEndian, EndianAction.NeverSwap })
      {
        foreach (DateTimeKind kind in new[] { DateTimeKind.Utc, DateTimeKind.Local, DateTimeKind.Unspecified })
        {
          MsgPackSettings ls = new MsgPackSettings { UseIndexedSchema = false, EndianAction = endian, ReadDateTimeKind = kind };
          LsMsgPackSerializer lt = new LsMsgPackSerializer(new LsMsgPackOptions { UseIndexedSchema = false, EndianAction = endian, ReadDateTimeKind = kind, UseRegisteredContexts = false });
          foreach (DateTime moment in Moments())
          {
            byte[] expected = MsgPackSerializer.Serialize(moment, typeof(DateTime), ls);
            byte[] data = lt.Serialize(moment);
            CollectionAssert.AreEqual(expected, data, $"{moment:O} ({moment.Kind}), {endian}");
            DateTime lsRead = (DateTime)MsgPackSerializer.Deserialize(typeof(DateTime), data, ls);
            DateTime ltRead = lt.Deserialize<DateTime>(data);
            Assert.AreEqual(lsRead.Ticks, ltRead.Ticks, $"{moment:O} read as {kind}, {endian}");
            Assert.AreEqual(lsRead.Kind, ltRead.Kind, $"{moment:O} read as {kind}, {endian}");
          }
        }
      }
    }

    /// <summary>
    /// Strings of up to 300 chars, ASCII and with one other char at every position (LsMsgPack checks and converts ASCII strings of up to 255 chars in blocks of 4, 8 and 16 bytes or chars, overlapping).
    /// </summary>
    private static IEnumerable<string> AsciiAndOtherStrings()
    {
      string[] others = { "\u0080", "é", "ÿ", "Ā", "߿", "€", "耀", "￿", "😀", "\uD83D" }; // the last one a lone surrogate
      for (int length = 0; length <= 300; length++)
      {
        char[] chars = new char[length];
        for (int t = 0; t < length; t++)
          chars[t] = (char)(t % 2 == 0 ? 0x21 + t % 40 : 0x7F - t % 40); // up to DEL, the last ASCII char
        string ascii = new string(chars);
        yield return ascii;
        for (int at = 0; at < length; at++)
          for (int o = 0; o < (length <= 40 ? others.Length : 2); o++) // longer ones: a 2 byte char and one only the high byte of a char tells
            yield return ascii.Substring(0, at) + others[length <= 40 ? o : 1 + 2 * o] + ascii.Substring(at + 1);
      }
    }

    /// <summary>
    /// Strings: the bytes LsMsgPack writes and the strings it reads, as LsMsgPackDebug (the encoder's bytes), alone and in an array (other positions in the buffer).
    /// </summary>
    [TestMethod]
    public void Strings_AsLsMsgPackWritesAndReadsThem()
    {
      MsgPackSettings ls = new MsgPackSettings { UseIndexedSchema = false };
      List<string> all = new List<string>();
      foreach (string value in AsciiAndOtherStrings())
      {
        all.Add(value);
        byte[] expected = MsgPackSerializer.Serialize(value, typeof(string), ls);
        byte[] data = Plain.Serialize(value);
        CollectionAssert.AreEqual(expected, data, $"\"{value}\" ({value.Length} chars)");
        Assert.AreEqual(MsgPackSerializer.Deserialize(typeof(string), data, ls), Plain.Deserialize<string>(data), $"\"{value}\" ({value.Length} chars)");
      }
      string[] array = all.ToArray();
      byte[] expectedArray = MsgPackSerializer.Serialize(array, typeof(string[]), ls);
      CollectionAssert.AreEqual(expectedArray, Plain.Serialize(array));
      CollectionAssert.AreEqual((string[])MsgPackSerializer.Deserialize(typeof(string[]), expectedArray, ls), Plain.Deserialize<string[]>(expectedArray)); // a lone surrogate reads as U+FFFD
    }

    /// <summary>
    /// A string with ASCII chars before its first other char where the buffer grows: the ASCII chars are written ahead of the position before the space for the rest is ensured, and were lost
    /// when that grew the buffer (read as NUL chars). On a new thread (a new buffer of the thread's state), the payload one byte longer per call, so each size of the buffer meets the string.
    /// </summary>
    [TestMethod]
    public void StringsWithAsciiPrefix_WhereTheBufferGrows()
    {
      string[] targets = { "abcdefghé", new string('x', 40) + "€ tail", "abcdefghijklmnopqrstuvwxyz01234é" };
      Exception failure = null;
      System.Threading.Thread thread = new System.Threading.Thread(() =>
      {
        try
        {
          LsMsgPackSerializer serializer = new LsMsgPackSerializer(new LsMsgPackOptions { UseIndexedSchema = false, UseRegisteredContexts = false });
          foreach (string target in targets)
          {
            for (int filler = 0; filler < 9000; filler++) // the buffer starts at 1 KB and doubles
            {
              string[] read = serializer.Deserialize<string[]>(serializer.Serialize(new[] { new string('a', filler), target }));
              Assert.AreEqual(target, read[1], $"after {filler} chars");
            }
          }
        }
        catch (Exception e)
        {
          failure = e;
        }
      });
      thread.Start();
      thread.Join();
      if (failure != null)
        throw failure;
    }

    /// <summary>
    /// Strs of up to 300 bytes with a byte that is not ASCII at every position (UTF-8 and bytes that are not UTF-8): read as LsMsgPackDebug reads them.
    /// </summary>
    [TestMethod]
    public void Strs_WithOtherBytes_ReadAsLsMsgPackDebug()
    {
      MsgPackSettings ls = new MsgPackSettings { UseIndexedSchema = false };
      foreach (byte other in new byte[] { 0x80, 0xC3, 0xE9, 0xFF })
      {
        for (int length = 1; length <= 300; length++)
        {
          for (int at = 0; at < length; at++)
          {
            byte[] data = new byte[length + 3];
            data[0] = 0xDA; // str 16, also for the lengths a fixstr or str 8 has
            data[1] = (byte)(length >> 8);
            data[2] = (byte)length;
            for (int t = 0; t < length; t++)
              data[t + 3] = (byte)(0x20 + t % 0x5F);
            data[at + 3] = other;
            Assert.AreEqual(MsgPackSerializer.Deserialize(typeof(string), data, ls), Plain.Deserialize<string>(data), $"0x{other:X2} at {at} of {length}");
            if (at + 1 < length)
            {
              data[at + 4] = 0xA9; // a complete sequence when other starts one
              Assert.AreEqual(MsgPackSerializer.Deserialize(typeof(string), data, ls), Plain.Deserialize<string>(data), $"0x{other:X2} 0xA9 at {at} of {length}");
            }
          }
        }
      }
    }
  }
}
