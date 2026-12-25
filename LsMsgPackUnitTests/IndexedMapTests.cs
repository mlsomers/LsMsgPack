using LsMsgPack;
using LsMsgPack.TypeResolving.Filters;
using LsMsgPack.TypeResolving.Interfaces;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Collections.Generic;
using System.Reflection;

namespace LsMsgPackUnitTests
{
  /// <summary>
  /// Maps with the indexed schema: the compiled and generated writers and readers have the keys (the positions of the properties) as constants, and leave everything else to the runtime's plans or the loop
  /// over the keys. (NumberRunTests and NumberReadRunTests run them with every number, changed data and other orders.)
  /// </summary>
  [TestClass]
  public class IndexedMapTests
  {
    private const BindingFlags Internal = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

    /// <summary>More than 128 properties: the keys from 128 on take two bytes.</summary>
    public class ImWide
    {
      public int P000 { get; set; } public int P001 { get; set; } public int P002 { get; set; } public int P003 { get; set; }
      public int P004 { get; set; } public int P005 { get; set; } public int P006 { get; set; } public int P007 { get; set; }
      public int P008 { get; set; } public int P009 { get; set; } public int P010 { get; set; } public int P011 { get; set; }
      public int P012 { get; set; } public int P013 { get; set; } public int P014 { get; set; } public int P015 { get; set; }
      public int P016 { get; set; } public int P017 { get; set; } public int P018 { get; set; } public int P019 { get; set; }
      public int P020 { get; set; } public int P021 { get; set; } public int P022 { get; set; } public int P023 { get; set; }
      public int P024 { get; set; } public int P025 { get; set; } public int P026 { get; set; } public int P027 { get; set; }
      public int P028 { get; set; } public int P029 { get; set; } public int P030 { get; set; } public int P031 { get; set; }
      public int P032 { get; set; } public int P033 { get; set; } public int P034 { get; set; } public int P035 { get; set; }
      public int P036 { get; set; } public int P037 { get; set; } public int P038 { get; set; } public int P039 { get; set; }
      public int P040 { get; set; } public int P041 { get; set; } public int P042 { get; set; } public int P043 { get; set; }
      public int P044 { get; set; } public int P045 { get; set; } public int P046 { get; set; } public int P047 { get; set; }
      public int P048 { get; set; } public int P049 { get; set; } public int P050 { get; set; } public int P051 { get; set; }
      public int P052 { get; set; } public int P053 { get; set; } public int P054 { get; set; } public int P055 { get; set; }
      public int P056 { get; set; } public int P057 { get; set; } public int P058 { get; set; } public int P059 { get; set; }
      public int P060 { get; set; } public int P061 { get; set; } public int P062 { get; set; } public int P063 { get; set; }
      public int P064 { get; set; } public int P065 { get; set; } public int P066 { get; set; } public int P067 { get; set; }
      public int P068 { get; set; } public int P069 { get; set; } public int P070 { get; set; } public int P071 { get; set; }
      public int P072 { get; set; } public int P073 { get; set; } public int P074 { get; set; } public int P075 { get; set; }
      public int P076 { get; set; } public int P077 { get; set; } public int P078 { get; set; } public int P079 { get; set; }
      public int P080 { get; set; } public int P081 { get; set; } public int P082 { get; set; } public int P083 { get; set; }
      public int P084 { get; set; } public int P085 { get; set; } public int P086 { get; set; } public int P087 { get; set; }
      public int P088 { get; set; } public int P089 { get; set; } public int P090 { get; set; } public int P091 { get; set; }
      public int P092 { get; set; } public int P093 { get; set; } public int P094 { get; set; } public int P095 { get; set; }
      public int P096 { get; set; } public int P097 { get; set; } public int P098 { get; set; } public int P099 { get; set; }
      public int P100 { get; set; } public int P101 { get; set; } public int P102 { get; set; } public int P103 { get; set; }
      public int P104 { get; set; } public int P105 { get; set; } public int P106 { get; set; } public int P107 { get; set; }
      public int P108 { get; set; } public int P109 { get; set; } public int P110 { get; set; } public int P111 { get; set; }
      public int P112 { get; set; } public int P113 { get; set; } public int P114 { get; set; } public int P115 { get; set; }
      public int P116 { get; set; } public int P117 { get; set; } public int P118 { get; set; } public int P119 { get; set; }
      public int P120 { get; set; } public int P121 { get; set; } public int P122 { get; set; } public int P123 { get; set; }
      public int P124 { get; set; } public int P125 { get; set; } public int P126 { get; set; } public int P127 { get; set; }
      public int P128 { get; set; } public int P129 { get; set; } public int P130 { get; set; } public int P131 { get; set; }
      public int P132 { get; set; } public int P133 { get; set; } public int P134 { get; set; } public int P135 { get; set; }
      public int P136 { get; set; } public int P137 { get; set; } public int P138 { get; set; } public int P139 { get; set; }
    }

    public struct ImVec { public float X { get; set; } public float Y { get; set; } }
    public class ImRange { public int From { get; set; } public int To { get; set; } }
    public class ImAll
    {
      public int Id { get; set; }
      public ImVec Position { get; set; }
      public string Text { get; set; }
      public ImRange Range { get; set; }
      public int? Maybe { get; set; }
    }

    private static ImAll Value()
    {
      return new ImAll { Id = 7, Position = new ImVec { Y = 2.5f }, Text = "text", Range = new ImRange { From = 300 }, Maybe = -1 };
    }

    /// <param name="code">0: the runtime's plans, 1: compiled at once, 2: the source generator's code</param>
    private static LsMsgPackSerializer Create(LsMsgPackOptions options, int code)
    {
      LsMsgPackOptions copy = options.Clone();
      copy.UseRegisteredContexts = false;
      copy.CompileWritersAfter = copy.CompileReadersAfter = code == 1 ? 0 : -1;
      if (code == 2)
        copy.Contexts = new LsMsgPackContext[] { TestMsgPackContext.Default };
      return new LsMsgPackSerializer(copy);
    }

    private static LsMsgPackOptions Options(bool reference)
    {
      return new LsMsgPackOptions { ObjectLayout = ObjectLayout.Map, WriteSchemaReference = reference, SchemaStore = reference ? new SchemaStore() : null };
    }

    [TestMethod]
    [DataRow(1)]
    [DataRow(2)]
    public void KeysOfTwoBytes(int code)
    {
      PropertyInfo[] props = typeof(ImWide).GetProperties();
      Assert.IsGreaterThan(130, props.Length);
      foreach (bool reference in new[] { false, true })
        foreach (bool compact in new[] { true, false })
          foreach (bool filter in new[] { true, false })
          {
            LsMsgPackOptions options = Options(reference);
            options.DynamicallyCompact = compact;
            options.DynamicFilters = filter ? new IMsgPackPropertyIncludeDynamically[] { new FilterDefaultValues() } : new IMsgPackPropertyIncludeDynamically[0];
            LsMsgPackSerializer runtime = Create(options, 0), other = Create(options, code);
            for (int step = 1; step < 140; step += 9)
            {
              ImWide value = new ImWide();
              for (int t = 0; t < props.Length; t += step)
                props[t].SetValue(value, t * 100 - 500);
              props[props.Length - 1].SetValue(value, step);
              byte[] expected = runtime.Serialize(value);
              string what = $"reference {reference}, compact {compact}, filter {filter}, step {step}";
              CollectionAssert.AreEqual(expected, other.Serialize(value), what);
              CollectionAssert.AreEqual(expected, runtime.Serialize(other.Deserialize<ImWide>(expected)), what + ", read again");
            }
          }
    }

    /// <summary>
    /// The ids of a session are the positions, which the writers recognize by reference: with any other array of keys, for the object or one within it, the runtime's writers take over (the same bytes here,
    /// since the array is a copy; a session that has other ids than the positions is not known to happen).
    /// </summary>
    [TestMethod]
    [DataRow(1)]
    [DataRow(2)]
    public void OtherKeysThanTheConstants_WrittenByTheRuntime(int code)
    {
      LsMsgPackSerializer serializer = Create(Options(true), code);
      byte[] expected = null;
      for (int t = 0; t < 3; t++) // the first ones grow the schema
        expected = serializer.Serialize(Value());
      object inner = typeof(LsMsgPackSerializer).GetField("_serializer", Internal).GetValue(serializer);
      foreach (Type type in new[] { typeof(ImVec), typeof(ImRange), typeof(ImAll) })
      {
        object plan = inner.GetType().GetMethod("Plan", Internal).Invoke(inner, new object[] { type, false });
        FieldInfo last = plan.GetType().GetField("LastSession", Internal);
        object ids = last.GetValue(plan);
        byte[][] keys = (byte[][])ids.GetType().GetField("Keys", Internal).GetValue(ids);
        Assert.AreSame(plan.GetType().GetField("IndexKeys", Internal).GetValue(plan), keys, type.Name + ": the session has the plan's own keys");
        last.SetValue(plan, ids.GetType().GetConstructors(Internal)[0].Invoke(new[] { ids.GetType().GetField("Settings", Internal).GetValue(ids), ids.GetType().GetField("Infos", Internal).GetValue(ids), keys.Clone() }));
        CollectionAssert.AreEqual(expected, serializer.Serialize(Value()), type.Name);
      }
    }

    /// <summary>
    /// Data in the class's order is read straight-line, the loop is compiled when a schema has another order.
    /// </summary>
    [TestMethod]
    public void TheLoop_OnlyForOtherOrders()
    {
      foreach (bool reference in new[] { false, true })
      {
        LsMsgPackOptions options = Options(reference);
        LsMsgPackSerializer serializer = Create(options, 1);
        byte[] data = serializer.Serialize(Value());
        CollectionAssert.AreEqual(data, serializer.Serialize(serializer.Deserialize<ImAll>(data)));
        Assert.IsTrue(Has(serializer, "_map"));
        Assert.IsFalse(Has(serializer, "_loop"), "not needed");

        byte[] other = Create(new LsMsgPackOptions { ObjectLayout = ObjectLayout.Map, PropertyOrder = PropertyOrder.Alphabetical }, 0).Serialize(Value());
        for (int t = 0; t < 3; t++)
        {
          CollectionAssert.AreEqual(data, serializer.Serialize(serializer.Deserialize<ImAll>(other)));
          CollectionAssert.AreEqual(data, serializer.Serialize(serializer.Deserialize<ImAll>(data)));
        }
        Assert.IsTrue(Has(serializer, "_loop"));
      }
    }

    private static bool Has(LsMsgPackSerializer serializer, string reader)
    {
      object inner = typeof(LsMsgPackSerializer).GetField("_serializer", Internal).GetValue(serializer);
      object plan = inner.GetType().GetMethod("GetReadPlan", Internal).Invoke(inner, new object[] { typeof(ImAll) });
      object code = plan.GetType().GetField("Code", Internal).GetValue(plan);
      return code.GetType().GetField(reader, Internal).GetValue(code) != null;
    }
  }
}
