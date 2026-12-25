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
  /// The compiled and generated readers read consecutive numbers with the position in a local (MsgPackReadRun), and small objects of numbers within the object that has them:
  /// the same values and errors as the runtime's plans, which read value by value, for any data. (NumberRunTests: the writers, with every number in all options.)
  /// </summary>
  [TestClass]
  public class NumberReadRunTests
  {
    public enum RrEnum : short { None, One, Two }
    public struct RrVec { public float X { get; set; } public float Y { get; set; } public float Z { get; set; } }
    public struct RrBox { public RrVec Min { get; set; } public byte Id { get; set; } }
    public struct RrMaybe { public int? A { get; set; } public bool? B { get; set; } }
    public class RrRange { public int From { get; set; } = -7; public ulong To { get; set; } = 9; }
    public class RrStep : RrRange { public int Step { get; set; } }
    public struct RrDefaults { [System.ComponentModel.DefaultValue(5)] public int Five { get; set; } public int Other { get; set; } }

    public class RrAll
    {
      public int Id { get; set; }
      public RrVec Position { get; set; }
      public string Text { get; set; }
      public RrEnum Kind { get; set; }
      public RrBox Box { get; set; }
      public RrMaybe Maybe { get; set; }
      public RrVec? MaybeVec { get; set; }
      public RrRange Range { get; set; }
      public double Double { get; set; }
      public bool? Flag { get; set; }
      public TimeSpan Time { get; set; }
      public RrDefaults Defaults { get; set; }
      public sbyte Last { get; set; }
    }

    /// <summary>The same names, other members: other orders, more, less and other types.</summary>
    public class RrOther
    {
      public class Vec { public double Z { get; set; } public int Y { get; set; } public float X { get; set; } }
      public class Three { public int From { get; set; } public int Extra { get; set; } public ulong To { get; set; } }
      public long Id { get; set; }
      public Vec Position { get; set; }
      public int Text { get; set; }
      public string Kind { get; set; }
      public Vec Box { get; set; }
      public Three Range { get; set; }
      public float Double { get; set; }
      public int Last { get; set; }
    }

    private static List<RrAll> Values()
    {
      return new List<RrAll>
      {
        new RrAll(),
        new RrAll
        {
          Id = 1001, Position = new RrVec { X = 1.5f, Y = -0.0f, Z = float.NaN }, Text = "text", Kind = RrEnum.Two, Box = new RrBox { Min = new RrVec { Y = 3 }, Id = 200 }, Maybe = new RrMaybe { B = false },
          MaybeVec = new RrVec { Z = 1 }, Range = new RrRange { From = 0, To = ulong.MaxValue }, Double = 1e300, Flag = true, Time = new TimeSpan(-5), Defaults = new RrDefaults { Five = 5, Other = 0 }, Last = -100
        },
        new RrAll { Id = -70000, Range = new RrStep { From = 4, Step = 3 }, Maybe = new RrMaybe { A = 300 }, Defaults = new RrDefaults { Five = 0, Other = 1 }, Last = 5 }
      };
    }

    private static IEnumerable<LsMsgPackOptions> AllOptions()
    {
      foreach (int schema in new[] { 0, 1, 2 }) // names, inline, reference
        foreach (ObjectLayout layout in new[] { ObjectLayout.Array, ObjectLayout.Map })
          foreach (bool filter in new[] { false, true })
            yield return new LsMsgPackOptions
            {
              UseIndexedSchema = schema > 0, WriteSchemaReference = schema == 2, SchemaStore = schema == 2 ? new SchemaStore() : null, ObjectLayout = layout,
              DynamicFilters = filter ? new IMsgPackPropertyIncludeDynamically[] { new FilterDefaultValues() } : new IMsgPackPropertyIncludeDynamically[0]
            };
      yield return new LsMsgPackOptions { UseIndexedSchema = false, TrimTrailingNulls = true };
      yield return new LsMsgPackOptions { UseIndexedSchema = false, EndianAction = EndianAction.NeverSwap };
      yield return new LsMsgPackOptions { UseIndexedSchema = false, PropertyNameCaseInsensitive = true, ObjectLayout = ObjectLayout.Map };
      yield return new LsMsgPackOptions { UseIndexedSchema = false, PropertyNamingPolicy = MsgPackNamingPolicy.CamelCase, ObjectLayout = ObjectLayout.Map };
      yield return new LsMsgPackOptions { ReferenceHandling = ReferenceHandling.Preserve };
      yield return new LsMsgPackOptions { ReferenceHandling = ReferenceHandling.Preserve, ObjectLayout = ObjectLayout.Map };
      yield return new LsMsgPackOptions { DynamicallyCompact = false, ObjectLayout = ObjectLayout.Map };
      yield return new LsMsgPackOptions { DynamicallyCompact = false, EndianAction = EndianAction.NeverSwap, ObjectLayout = ObjectLayout.Map };
      yield return new LsMsgPackOptions { ObjectCreation = ObjectCreation.Uninitialized };
    }

    private static string Describe(LsMsgPackOptions o)
    {
      return $"schema {o.UseIndexedSchema}, reference {o.WriteSchemaReference}, {o.ObjectLayout}, {o.DynamicFilters.Length} filters, trim {o.TrimTrailingNulls}, {o.EndianAction}, {o.ReferenceHandling}, {o.ObjectCreation}, ignoring case {o.PropertyNameCaseInsensitive}, depth {o.MaxDepth}, {o.MaxObjects} objects, {o.MaxItems} items";
    }

    /// <param name="reader">0: the runtime's plans, 1: compiled at once, 2: the source generator's code</param>
    private static LsMsgPackSerializer Create(LsMsgPackOptions options, int reader)
    {
      LsMsgPackOptions copy = options.Clone();
      copy.UseRegisteredContexts = false;
      copy.CompileWritersAfter = -1;
      copy.CompileReadersAfter = reader == 1 ? 0 : -1;
      if (reader == 2)
        copy.Contexts = new LsMsgPackContext[] { TestMsgPackContext.Default };
      return new LsMsgPackSerializer(copy);
    }

    private static readonly LsMsgPackSerializer Printer = Create(new LsMsgPackOptions { UseIndexedSchema = false, DynamicFilters = new IMsgPackPropertyIncludeDynamically[0] }, 0);

    /// <summary>
    /// The value read (every member, as bytes) or the error.
    /// </summary>
    private static string Outcome<T>(LsMsgPackSerializer serializer, byte[] data, int count)
    {
      try
      {
        return BitConverter.ToString(Printer.Serialize(serializer.Deserialize<T>(data, 0, count)));
      }
      catch (Exception ex)
      {
        return ex.GetType().Name + ": " + ex.Message;
      }
    }

    private static void Same<T>(LsMsgPackSerializer runtime, LsMsgPackSerializer other, byte[] data, int count, string what)
    {
      string expected = Outcome<T>(runtime, data, count);
      string actual = Outcome<T>(other, data, count);
      if (expected != actual)
        Assert.Fail($"{what}, {typeof(T).Name}: {BitConverter.ToString(data, 0, count)}\nexpected {expected}\nactual   {actual}");
    }

    /// <summary>
    /// Every byte replaced by one of each kind of format (also a nil, headers of other lengths, a reserved key), and the data ending at every byte: read into the class and into one with other members.
    /// </summary>
    [TestMethod]
    [DataRow(1)]
    [DataRow(2)]
    public void ChangedData_SameValuesAndErrorsAsTheRuntimesPlans(int reader)
    {
      byte[] replacements = { 0x00, 0x7F, 0x80, 0x83, 0x90, 0x92, 0x93, 0x94, 0xA0, 0xA1, 0xC0, 0xC1, 0xC2, 0xC3, 0xC4, 0xCA, 0xCB, 0xCC, 0xCD, 0xCE, 0xCF, 0xD0, 0xD1, 0xD2, 0xD3, 0xD4, 0xDC, 0xDE, 0xE0, 0xFF };
      foreach (LsMsgPackOptions options in AllOptions())
      {
        LsMsgPackSerializer runtime = Create(options, 0), other = Create(options, reader);
        foreach (RrAll value in Values())
        {
          byte[] data = runtime.Serialize(value);
          string what = Describe(options);
          Same<RrAll>(runtime, other, data, data.Length, what);
          Same<RrOther>(runtime, other, data, data.Length, what);
          int body = options.WriteSchemaReference ? 18 : options.UseIndexedSchema ? data.Length - BodyLength(options, value) : 0; // a changed schema is read before the objects
          for (int t = body; t < data.Length; t++)
          {
            Same<RrAll>(runtime, other, data, t, what + ", cut off");
            byte original = data[t];
            for (int r = 0; r < replacements.Length; r++)
            {
              data[t] = replacements[r];
              Same<RrAll>(runtime, other, data, data.Length, what + ", byte " + t);
            }
            data[t] = original;
          }
        }
      }
    }

    private static int BodyLength(LsMsgPackOptions options, RrAll value)
    {
      LsMsgPackOptions reference = options.Clone();
      reference.SchemaStore = new SchemaStore();
      reference.WriteSchemaReference = true;
      return Create(reference, 0).Serialize(value).Length - 18;
    }

    /// <summary>
    /// The objects read within another one count for MaxDepth, MaxObjects and MaxItems.
    /// </summary>
    [TestMethod]
    [DataRow(1)]
    [DataRow(2)]
    public void Limits_CountTheObjectsWithinTheObject(int reader)
    {
      foreach (bool schema in new[] { false, true })
        foreach (ObjectLayout layout in new[] { ObjectLayout.Array, ObjectLayout.Map })
          for (int limit = 0; limit < 70; limit++)
          {
            foreach (int kind in new[] { 0, 1, 2, 3 })
            {
              LsMsgPackOptions options = new LsMsgPackOptions { UseIndexedSchema = schema, ObjectLayout = layout };
              List<RrAll> values = Values();
              byte[][] data = values.Select(v => Create(options, 0).Serialize(v)).ToArray();
              if (kind == 0) options.MaxDepth = limit;
              if (kind == 1 || kind == 3) options.MaxObjects = limit;
              if (kind == 2) options.MaxItems = limit;
              if (kind == 3) options.MaxItems = 3 * limit;
              LsMsgPackSerializer runtime = Create(options, 0), other = Create(options, reader);
              for (int t = 0; t < data.Length; t++)
                Same<RrAll>(runtime, other, data[t], data[t].Length, Describe(options));
            }
          }
    }

    /// <summary>
    /// The bodies of writers whose classes have the members in another order: the schema says which is which, also for the objects within the object, several schemas in turn.
    /// </summary>
    [TestMethod]
    [DataRow(1)]
    [DataRow(2)]
    public void SchemasOfOtherOrders_InTurn(int reader)
    {
      RrAll value = Values()[1];
      byte[][] data = new[] { PropertyOrder.Declaration, PropertyOrder.Alphabetical }.SelectMany(order => new[] { ObjectLayout.Array, ObjectLayout.Map }
        .Select(layout => Create(new LsMsgPackOptions { PropertyOrder = order, ObjectLayout = layout }, 0).Serialize(value))).ToArray();
      foreach (PropertyOrder own in new[] { PropertyOrder.Declaration, PropertyOrder.Alphabetical })
      {
        LsMsgPackSerializer other = Create(new LsMsgPackOptions { PropertyOrder = own }, reader);
        LsMsgPackSerializer runtime = Create(new LsMsgPackOptions { PropertyOrder = own }, 0);
        string[] expected = data.Select(d => Outcome<RrAll>(runtime, d, d.Length)).ToArray();
        for (int t = 0; t < 40; t++)
          Assert.AreEqual(expected[t * 7 % data.Length], Outcome<RrAll>(other, data[t * 7 % data.Length], data[t * 7 % data.Length].Length), own + " " + t);
      }
    }

    public class RrMade
    {
      public static int Created;
      public RrMade() { Created++; }
      public int A { get; set; } = 3;
      public int B { get; set; } = 4;
    }
    public class RrMakes { public int Id { get; set; } public RrMade Made { get; set; } public int After { get; set; } }

    /// <summary>
    /// A class read within the object is created once, also when its value is read by its own reader after all, and keeps what its constructor set for the entries the data does not have.
    /// </summary>
    [TestMethod]
    public void ClassWithinTheObject_CreatedOnce()
    {
      LsMsgPackSerializer maps = Create(new LsMsgPackOptions { UseIndexedSchema = false, ObjectLayout = ObjectLayout.Map }, 1);
      byte[][] made =
      {
        new byte[] { 0x82, 0xA1, (byte)'A', 1, 0xA1, (byte)'B', 2 }, new byte[] { 0x82, 0xA1, (byte)'B', 2, 0xA1, (byte)'A', 1 }, new byte[] { 0x81, 0xA1, (byte)'B', 2 }, new byte[] { 0x80 },
        new byte[] { 0x82, 0xA1, (byte)'A', 1, 0xA1, (byte)'C', 2 }
      };
      string[] expected = { "1 2", "1 2", "3 2", "3 4", "1 4" };
      for (int t = 0; t < made.Length; t++)
      {
        byte[] data = new byte[] { 0x83, 0xA2, (byte)'I', (byte)'d', 7, 0xA4, (byte)'M', (byte)'a', (byte)'d', (byte)'e' }.Concat(made[t]).Concat(new byte[] { 0xA5, (byte)'A', (byte)'f', (byte)'t', (byte)'e', (byte)'r', 9 }).ToArray();
        RrMade.Created = 0;
        RrMakes read = maps.Deserialize<RrMakes>(data);
        Assert.AreEqual(1, RrMade.Created, "map " + t);
        Assert.AreEqual(expected[t], read.Made.A + " " + read.Made.B, "map " + t);
        Assert.AreEqual(9, read.After);
      }
    }
  }
}
