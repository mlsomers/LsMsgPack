using LsMsgPack;
using LsMsgPack.TypeResolving.Filters;
using LsMsgPack.TypeResolving.Interfaces;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Collections.Generic;
using System.Linq;

namespace LsMsgPackUnitTests
{
  /// <summary>
  /// The compiled and generated writers write consecutive numbers with one reservation of the space (MsgPackRun), and small objects of numbers within the object that has them:
  /// the same bytes and errors as the runtime's plans, which write value by value.
  /// </summary>
  [TestClass]
  public class NumberRunTests
  {
    public enum NrByte : byte { Zero, Low = 1, High = 255 }
    public enum NrLong : long { Min = long.MinValue, Zero = 0, Max = long.MaxValue }

    public struct NrVec { public float X { get; set; } public float Y { get; set; } public double Z { get; set; } }
    public struct NrBox { public NrVec Min { get; set; } public NrVec Max { get; set; } public int Id { get; set; } }
    public struct NrMaybe { public int? A { get; set; } public bool? B { get; set; } public NrByte? C { get; set; } }
    public class NrRange { public int From { get; set; } public int To { get; set; } }
    public class NrStep : NrRange { public int Step { get; set; } }
    public sealed class NrSealed { public long Ticks { get; set; } public ushort Port { get; set; } }

    public class NrAll
    {
      public sbyte I8 { get; set; }
      public short I16 { get; set; }
      public int I32 { get; set; }
      public long I64 { get; set; }
      public byte U8 { get; set; }
      public ushort U16 { get; set; }
      public uint U32 { get; set; }
      public ulong U64 { get; set; }
      public string Text { get; set; }
      public int Alone { get; set; }
      public string Text2 { get; set; }
      public float Single { get; set; }
      public double Double { get; set; }
      public bool Bool { get; set; }
      public char Char { get; set; }
      public TimeSpan Time { get; set; }
      public NrByte Small { get; set; }
      public NrLong Large { get; set; }
      public int? MaybeInt { get; set; }
      public double? MaybeDouble { get; set; }
      public NrVec Position { get; set; }
      public NrVec Velocity { get; set; }
      public NrBox Box { get; set; }
      public NrMaybe Maybe { get; set; }
      public NrVec? MaybeVec { get; set; }
      public NrRange Range { get; set; }
      public NrRange Other { get; set; }
      public NrSealed Sealed { get; set; }
      public int AVeryLongPropertyNameOfMoreThan32Characters { get; set; }
      public int Größe { get; set; }
      public int Last { get; set; }
    }

    private static readonly long[] Numbers =
    {
      0, 1, -1, 31, 32, -32, -33, 127, 128, -128, -129, 255, 256, 32767, 32768, -32768, -32769, 65535, 65536, int.MaxValue, 2147483648, int.MinValue, -2147483649, uint.MaxValue, 4294967296, long.MaxValue, long.MinValue
    };

    private static NrAll Value(long n, bool full)
    {
      NrAll value = unchecked(new NrAll
      {
        I8 = (sbyte)n, I16 = (short)n, I32 = (int)n, I64 = n, U8 = (byte)n, U16 = (ushort)n, U32 = (uint)n, U64 = (ulong)n, Alone = (int)n, Single = n, Double = n, Bool = n > 0, Char = (char)n,
        Time = new TimeSpan(n), Small = (NrByte)n, Large = (NrLong)n, Position = new NrVec { Y = n }, AVeryLongPropertyNameOfMoreThan32Characters = (int)n, Größe = (int)n
      });
      if (!full)
        return value;
      value.Text = "text " + n;
      value.MaybeInt = unchecked((int)n);
      value.MaybeDouble = n;
      value.Velocity = new NrVec { X = float.NaN, Y = -0.0f, Z = double.NegativeInfinity };
      value.Box = new NrBox { Max = new NrVec { Z = n }, Id = unchecked((int)n) };
      value.Maybe = new NrMaybe { A = 0, C = NrByte.High };
      value.MaybeVec = new NrVec { X = n };
      value.Range = new NrRange { From = unchecked((int)n) };
      value.Other = n % 2 == 0 ? new NrStep { From = 5, Step = 1 } : new NrRange();
      value.Sealed = new NrSealed { Ticks = n };
      value.Last = 7;
      return value;
    }

    private static List<NrAll> Values()
    {
      List<NrAll> values = new List<NrAll> { new NrAll(), new NrAll { Velocity = new NrVec { X = -0.0f } } };
      foreach (long n in Numbers)
      {
        values.Add(Value(n, false));
        values.Add(Value(n, true));
      }
      return values;
    }

    private static IEnumerable<LsMsgPackOptions> AllOptions()
    {
      foreach (int schema in new[] { 0, 1, 2 }) // names, inline, reference
        foreach (ObjectLayout layout in new[] { ObjectLayout.Array, ObjectLayout.Map })
          foreach (bool filter in new[] { false, true })
            foreach (bool trim in layout == ObjectLayout.Array ? new[] { false, true } : new[] { false })
              foreach (bool compact in new[] { true, false })
                foreach (EndianAction endian in new[] { EndianAction.SwapIfCurrentSystemIsLittleEndian, EndianAction.NeverSwap })
                  yield return new LsMsgPackOptions
                  {
                    UseIndexedSchema = schema > 0, WriteSchemaReference = schema == 2, SchemaStore = schema == 2 ? new SchemaStore() : null, ObjectLayout = layout, TrimTrailingNulls = trim,
                    DynamicallyCompact = compact, EndianAction = endian,
                    DynamicFilters = filter ? new IMsgPackPropertyIncludeDynamically[] { new FilterDefaultValues() } : new IMsgPackPropertyIncludeDynamically[0]
                  };
      yield return new LsMsgPackOptions { UseIndexedSchema = false, ObjectLayout = ObjectLayout.Map, PropertyNamingPolicy = MsgPackNamingPolicy.CamelCase }; // other keys than the names the generated code has
      yield return new LsMsgPackOptions { UseIndexedSchema = false, ObjectLayout = ObjectLayout.Map, PropertyOrder = PropertyOrder.Alphabetical };
      yield return new LsMsgPackOptions { UseIndexedSchema = false, ReferenceHandling = ReferenceHandling.IgnoreCycles };
      yield return new LsMsgPackOptions { ReferenceHandling = ReferenceHandling.Preserve };
    }

    private static string Describe(LsMsgPackOptions o)
    {
      return $"schema {o.UseIndexedSchema}, reference {o.WriteSchemaReference}, {o.ObjectLayout}, {o.DynamicFilters.Length} filters, trim {o.TrimTrailingNulls}, compact {o.DynamicallyCompact}, {o.EndianAction}, {o.PropertyOrder}, {o.ReferenceHandling}";
    }

    /// <param name="writer">0: the runtime's plans, 1: compiled at once, 2: the source generator's code</param>
    private static LsMsgPackSerializer Create(LsMsgPackOptions options, int writer)
    {
      LsMsgPackOptions copy = options.Clone();
      copy.UseRegisteredContexts = false;
      copy.CompileWritersAfter = writer == 1 ? 0 : -1;
      if (writer == 2)
        copy.Contexts = new LsMsgPackContext[] { TestMsgPackContext.Default };
      return new LsMsgPackSerializer(copy);
    }

    [TestMethod]
    [DataRow(1)]
    [DataRow(2)]
    public void SameBytesAsTheRuntimesPlans(int writer)
    {
      List<NrAll> values = Values();
      List<string> differences = new List<string>();
      foreach (LsMsgPackOptions options in AllOptions())
      {
        LsMsgPackSerializer runtime = Create(options, 0), other = Create(options, writer);
        for (int t = 0; t < values.Count; t++)
        {
          byte[] expected = runtime.Serialize(values[t]);
          byte[] actual = other.Serialize(values[t]);
          if (!expected.AsSpan().SequenceEqual(actual))
            differences.Add($"{Describe(options)}, value {t}: {BitConverter.ToString(expected)} != {BitConverter.ToString(actual)}");
          else
            CollectionAssert.AreEqual(expected, runtime.Serialize(other.Deserialize<NrAll>(actual)), Describe(options) + ", read again, value " + t);
        }
        CollectionAssert.AreEqual(runtime.Serialize(values), other.Serialize(values), Describe(options) + ", the list");
        Assert.IsNotNull(CompiledWriterTests.WriterOf(other, typeof(NrAll), !options.UseIndexedSchema), Describe(options));
      }
      Assert.IsEmpty(differences, string.Join("\n", differences.Take(5)));
    }

    /// <summary>
    /// The runs start at every position near the end of the writer's buffer (1024 bytes at first), so each reservation grows it once.
    /// </summary>
    [TestMethod]
    [DataRow(1)]
    [DataRow(2)]
    public void RunsAtTheEndOfTheBuffer(int writer)
    {
      foreach (ObjectLayout layout in new[] { ObjectLayout.Array, ObjectLayout.Map })
      {
        LsMsgPackOptions options = new LsMsgPackOptions { UseIndexedSchema = false, ObjectLayout = layout };
        LsMsgPackSerializer runtime = Create(options, 0), other = Create(options, writer);
        NrAll value = Value(long.MinValue, true);
        for (int length = 200; length < 1040; length++)
        {
          value.Text = new string('a', length);
          byte[] expected = runtime.Serialize(value), actual = null;
          System.Threading.Thread thread = new System.Threading.Thread(() => actual = other.Serialize(value)); // a new thread has a new writer, which starts small
          thread.Start();
          thread.Join();
          CollectionAssert.AreEqual(expected, actual, layout + " " + length);
        }
      }
    }

    [TestMethod]
    public void MaxDepth_CountsTheObjectsWithinTheObject()
    {
      NrAll[] values = { new NrAll { Position = new NrVec { X = 1 } }, new NrAll { Range = new NrRange() }, new NrAll { Box = new NrBox { Id = 1 } }, new NrAll { Box = new NrBox { Min = new NrVec { X = 1 } } }, new NrAll() };
      foreach (ObjectLayout layout in new[] { ObjectLayout.Array, ObjectLayout.Map })
        for (int depth = 1; depth <= 4; depth++)
        {
          LsMsgPackOptions options = new LsMsgPackOptions { UseIndexedSchema = false, ObjectLayout = layout, MaxDepth = depth };
          for (int t = 0; t < values.Length; t++)
          {
            string expected = Outcome(Create(options, 0), values[t]);
            Assert.AreEqual(expected, Outcome(Create(options, 1), values[t]), $"{layout}, depth {depth}, value {t}, compiled");
            Assert.AreEqual(expected, Outcome(Create(options, 2), values[t]), $"{layout}, depth {depth}, value {t}, generated");
          }
        }
    }

    private static string Outcome(LsMsgPackSerializer serializer, NrAll value)
    {
      try
      {
        return BitConverter.ToString(serializer.Serialize(value));
      }
      catch (MsgPackException ex)
      {
        return ex.Message;
      }
    }

    public class NrNesting
    {
      public static LsMsgPackSerializer Serializer;
      public int Level { get; set; }
      public byte[] Inner { get { return Level == 0 ? null : Serializer.Serialize(new NrNesting { Level = Level - 1, Throws = Throws }); } set { } }
      public bool Throws;
      public int After { get { return Throws && Level == 0 ? throw new InvalidOperationException("level 0") : Level; } set { } }
    }

    /// <summary>
    /// A getter that serializes: each call has a writer of its own, also after calls that failed.
    /// </summary>
    [TestMethod]
    public void NestedCalls_AlsoAfterErrors()
    {
      NrNesting.Serializer = Create(new LsMsgPackOptions { UseIndexedSchema = false }, 1);
      byte[] expected = NrNesting.Serializer.Serialize(new NrNesting { Level = 4 });
      for (int t = 0; t < 3; t++)
      {
        Exception ex = null;
        try
        {
          NrNesting.Serializer.Serialize(new NrNesting { Level = 4, Throws = true });
        }
        catch (Exception thrown)
        {
          ex = thrown;
        }
        Assert.IsNotNull(ex);
        CollectionAssert.AreEqual(expected, NrNesting.Serializer.Serialize(new NrNesting { Level = 4 }));
      }
      NrNesting read = NrNesting.Serializer.Deserialize<NrNesting>(expected);
      Assert.AreEqual(4, read.Level);
    }
  }
}
