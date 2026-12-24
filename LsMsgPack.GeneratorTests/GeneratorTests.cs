using LsMsgPack.CodeAnalysis;
using LsMsgPack.Generated;
using LsMsgPack.Generator;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace LsMsgPack.GeneratorTests
{
  [TestClass]
  public class GeneratorTests
  {
    /// <summary>
    /// The invoice model of the benchmarks (BenchmarkInvoices), with a context. Since contract version 4 with fields too (opted in: the runtime's default).
    /// </summary>
    internal const string InvoiceModel = @"
using System;
using System.Collections.Generic;
using System.Runtime.Serialization;
using LsMsgPack;

namespace Shop
{
  public enum InvoiceStatus { Draft, Sent, Paid }
  public enum UnitOfMeasure : byte { Piece, Hour, Kilogram }

  public class Address
  {
    public string Street { get; set; }
    public string City { get; set; }
    [DataMember] public string PostalCode;
  }

  public class Customer
  {
    public int CustomerId { get; set; }
    public string CompanyName { get; set; }
    public Address BillingAddress { get; set; }
  }

  public struct Money
  {
    public decimal Amount { get; set; }
    public string Currency { get; set; }
    [DataMember] public byte Precision;
  }

  public struct Size { public float Width { get; set; } public float Height { get; set; } }
  public class Period { public int FromDay { get; set; } public int ToDay { get; set; } }

  public class InvoiceLine
  {
    public int LineNumber { get; set; }
    public decimal Quantity { get; set; }
    public UnitOfMeasure Unit { get; set; }
    public Money UnitPrice { get; set; }
    public int Pieces { get; set; }
    public long Weight { get; set; }
    public Size Box { get; set; }
    public Period Delivery { get; set; }
    [DataMember] private int _discountPercent;
  }

  public class Invoice
  {
    public Guid Id { get; set; }
    public DateTime InvoiceDate { get; set; }
    public DateTime? PaidDate { get; set; }
    public InvoiceStatus Status { get; set; }
    public Customer Customer { get; set; }
    public List<InvoiceLine> Lines { get; set; }
    public decimal Total { get; set; }
  }

  [LsMsgPackSerializable(typeof(Invoice))]
  public partial class ShopMsgPackContext : LsMsgPackContext { }
}
";

    [TestMethod]
    public void InvoiceModel_Snapshot()
    {
      GeneratorHarness.Result result = GeneratorHarness.Run(InvoiceModel);
      result.AssertCompiles();
      Assert.IsEmpty(result.CompileProblems, string.Join("\n", result.CompileProblems.Select(p => p.ToString())) + "\n" + result.AllGenerated);
      GeneratorHarness.AssertSnapshot(result, nameof(InvoiceModel_Snapshot));
    }

    [TestMethod]
    public void InvoiceModel_CompilesAsCSharp73ForNetStandard20()
    {
      GeneratorHarness.Result result = GeneratorHarness.Run(InvoiceModel, LanguageVersion.CSharp7_3, netStandard20: true);
      result.AssertCompiles();
      Assert.IsFalse(result.Generated.ContainsKey("LsMsgPack.Registration.g.cs"), "C# 7.3 has no module initializers");
      Assert.IsTrue(result.GeneratorDiagnostics.Any(d => d.Id == "LSMP109"), "Reports that the context is not registered");
      Assert.DoesNotContain("DynamicDependency", result.AllGenerated, ".NET Standard 2.0 does not have it");
    }

    [TestMethod]
    public void CSharp9ForNetStandard20_WritesTheModuleInitializerAttribute()
    {
      GeneratorHarness.Result result = GeneratorHarness.Run(InvoiceModel, LanguageVersion.CSharp9, netStandard20: true);
      result.AssertCompiles();
      Assert.Contains("class ModuleInitializerAttribute", result.Generated["LsMsgPack.Registration.g.cs"]);
    }

    [TestMethod]
    public void Net8_RegistersWithoutPolyfills()
    {
      GeneratorHarness.Result result = GeneratorHarness.Run(InvoiceModel);
      string registration = result.Generated["LsMsgPack.Registration.g.cs"];
      Assert.Contains("GeneratedTypes.Register(global::Shop.ShopMsgPackContext.Default)", registration);
      Assert.DoesNotContain("class ModuleInitializerAttribute", registration);
      Assert.Contains("DynamicDependency", result.AllGenerated);
    }

    [TestMethod]
    public void ReachableTypes_AreIncluded()
    {
      GeneratorHarness.Result result = GeneratorHarness.Run(InvoiceModel);
      string code = result.AllGenerated;
      foreach (string expected in new[] {
        "Object<global::Shop.Invoice>(() => new global::Shop.Invoice(), new LsMsgPackCode0()",
        "Object<global::Shop.Customer>(",
        "Object<global::Shop.Address>(",
        "Object<global::Shop.InvoiceLine>(",
        "Enum<global::Shop.InvoiceStatus>()",
        "Enum<global::Shop.UnitOfMeasure>()",
        "Nullable<global::System.DateTime>()",
        "List<global::Shop.InvoiceLine>()",
        "Property<global::Shop.Invoice, global::System.Guid>(\"Id\", o => o.Id, (o, v) => o.Id = v)" })
        Assert.Contains(expected, code);
    }

    /// <summary>
    /// Collections the runtime fills itself (LsMsgPack.Core's CollectionInfo): what it makes for them must exist under NativeAOT.
    /// </summary>
    private const string CollectionsModel = @"
using System.Collections.Generic;
using System.Collections.Frozen;
using System.Collections.Immutable;
using LsMsgPack;

namespace Shelf
{
  public class Item
  {
    public string Name { get; set; }
  }

  public class OnlyCollections // no member the generated code reads itself
  {
    public HashSet<string> Tags { get; set; }
  }

  public class Box
  {
    public IList<int> Counts { get; set; }
    public IReadOnlyList<Item> Items { get; set; }
    public HashSet<string> Tags { get; set; }
    public ImmutableArray<int> Fixed { get; set; }
    public IImmutableSet<string> Codes { get; set; }
    public FrozenSet<string> Frozen { get; set; }
    public ImmutableDictionary<string, int> Index { get; set; }
    public Dictionary<string, double> Weights { get; set; }
    public OnlyCollections Inner { get; set; }
  }

  [LsMsgPackSerializable(typeof(Box))]
  public partial class ShelfMsgPackContext : LsMsgPackContext { }
}
";

    [TestMethod]
    public void Collections_TheTypesTheRuntimeMakesAreDescribed()
    {
      GeneratorHarness.Result result = GeneratorHarness.Run(CollectionsModel);
      result.AssertCompiles();
      Assert.IsEmpty(result.CompileProblems, string.Join("\n", result.CompileProblems.Select(p => p.ToString()))); // no empty switch blocks (CS1522)
      string code = result.AllGenerated;
      foreach (string expected in new[] {
        ".Array<int>()", // the elements are read into an array (for Core's conversions: not in bulk)
        "Array<string>()",
        "Array<global::System.Collections.Generic.KeyValuePair<string, int>>()", // an immutable dictionary's factory takes the pairs
        ".BulkList<int>()", // created for IList<int>, read in bulk
        "CollectionInterface<global::System.Collections.Generic.IList<int>>()", // their typed readers
        "HashSet<string>()",
        "Dictionary<string, double>()",
        "List<global::Shelf.Item>()", // created for IReadOnlyList<Item>
        "Collection<global::System.Collections.Immutable.ImmutableArray<int>, int>(items => global::System.Collections.Immutable.ImmutableArray.CreateRange<int>(items))",
        "Collection<global::System.Collections.Immutable.ImmutableHashSet<string>, string>(items => global::System.Collections.Immutable.ImmutableHashSet.CreateRange<string>(items))", // created for IImmutableSet<string>
        "Collection<global::System.Collections.Frozen.FrozenSet<string>, string>(items => global::System.Collections.Frozen.FrozenSet.ToFrozenSet<string>(items))",
        "Collection<global::System.Collections.Immutable.ImmutableDictionary<string, int>, global::System.Collections.Generic.KeyValuePair<string, int>>(items => global::System.Collections.Immutable.ImmutableDictionary.CreateRange<string, int>(items))",
        "DynamicDependency(global::System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicMethods, typeof(global::System.Collections.Immutable.ImmutableArray))" })
        Assert.Contains(expected, code, expected);
      Assert.DoesNotContain("Array<global::System.Collections.Generic.KeyValuePair<string, double>>()", code, "A dictionary is filled by its Add");
    }

    private const string BulkModel = @"
using System;
using System.Collections.Generic;
using LsMsgPack;

namespace Numbers
{
  public enum Color { Red, Green }

  public class Series
  {
    public int[] Ints { get; set; }
    public List<long> Longs { get; set; }
    public HashSet<Guid> Ids { get; set; }
    public List<sbyte> Signed { get; set; }
    public decimal[] Amounts { get; set; }
    public IList<double> Implied { get; set; }
    public HashSet<float> Floats { get; set; }
    public float[] FloatArray { get; set; }
    public List<int?> Nullables { get; set; }
    public List<Color> Colors { get; set; }
    public List<DateTime> Dates { get; set; }
    public sbyte[] Bin { get; set; }
  }

  [LsMsgPackSerializable(typeof(Series))]
  public partial class NumbersMsgPackContext : LsMsgPackContext { }
}
";

    [TestMethod]
    public void BulkCollections_OnlyTheElementTypesUsed()
    {
      GeneratorHarness.Result result = GeneratorHarness.Run(BulkModel);
      result.AssertCompiles();
      string code = result.AllGenerated;
      foreach (string expected in new[] {
        ".BulkArray<int>()",
        ".BulkList<long>()",
        ".BulkHashSet<global::System.Guid>()",
        ".BulkList<sbyte>()",
        ".BulkArray<decimal>()",
        ".BulkList<double>()", // created for IList<double>
        ".Array<double>()", // only the elements of the interface: for Core's conversions, not in bulk
        ".Array<global::System.Guid>()", // the elements of the set
        ".BulkHashSet<float>()",
        ".BulkArray<float>()", // also a property: in bulk, though it is the elements of the set too
        ".List<int?>()",
        ".List<global::Numbers.Color>()",
        ".BulkList<global::System.DateTime>()" })
        Assert.Contains(expected, code, expected);
      foreach (string unexpected in new[] { ".BulkArray<double>()", ".BulkArray<long>()", ".BulkArray<global::System.Guid>()", ".Array<sbyte>()", ".BulkArray<sbyte>()" })
        Assert.DoesNotContain(unexpected, code, unexpected);
    }

    [TestMethod]
    public void ContractVersion_IsTheRuntimes()
    {
#pragma warning disable MSTEST0032 // both are constants, always equal when this compiles: it fails when one changes without the other
      Assert.AreEqual(GeneratedContract.Current, Emitter.ContractVersion);
#pragma warning restore MSTEST0032
    }

    [TestMethod]
    public void GeneratedContext_IsUsableAndRegistered()
    {
      GeneratorHarness.Result result = GeneratorHarness.Run(InvoiceModel.Replace("namespace Shop", "namespace ShopLoaded"), assemblyName: "ShopLoaded");
      Assembly assembly = GeneratorHarness.Load(result);
      Type contextType = assembly.GetType("ShopLoaded.ShopMsgPackContext");
      LsMsgPackContext context = (LsMsgPackContext)contextType.GetProperty("Default").GetValue(null); // runs the module initializer
      Assert.IsTrue(context.IsUsable);
      Assert.AreEqual(GeneratedContract.Current, context.ContractVersion);

      MethodInfo find = typeof(GeneratedTypes).GetMethod("Find", BindingFlags.Static | BindingFlags.NonPublic, null, new[] { typeof(Type) }, null);
      Assert.IsNotNull(find.Invoke(null, new object[] { assembly.GetType("ShopLoaded.Invoice") }), "The module initializer registered the context");
    }

    #region Properties

    [TestMethod]
    public void Setters_NotAccessible_AreLeftToReflection()
    {
      GeneratorHarness.Result result = GeneratorHarness.Run(@"
using LsMsgPack;
namespace M
{
  public class Settable
  {
    public string Init { get; init; }
    public string PrivateSet { get; private set; }
    public string PrivateGet { private get; set; }
    public string ReadOnly { get; }
    internal string Internal { get; set; }
    public static string Static { get; set; }
    public string this[int index] { get { return null; } set { } }
    public string @class { get; set; }
  }

  [LsMsgPackSerializable(typeof(Settable))]
  public partial class Context : LsMsgPackContext { }
}");
      result.AssertCompiles();
      string code = result.AllGenerated;
      Assert.Contains("Property<global::M.Settable, string>(\"Init\", o => o.Init, (o, v) => LsMsgPackSet", code);
      Assert.Contains("Property<global::M.Settable, string>(\"PrivateSet\", o => o.PrivateSet, null)", code);
      Assert.Contains("Property<global::M.Settable, string>(\"PrivateGet\", null, (o, v) => o.PrivateGet = v)", code);
      Assert.Contains("Property<global::M.Settable, string>(\"ReadOnly\", o => o.ReadOnly, null)", code);
      Assert.Contains("Property<global::M.Settable, string>(\"class\", o => o.@class, (o, v) => o.@class = v)", code);
      Assert.DoesNotContain("\"Internal\"", code, "not public: the runtime does not see it");
      Assert.DoesNotContain("\"Static\"", code);
      Assert.AreEqual(1, result.GeneratorDiagnostics.Count(d => d.Id == "LSMP104"), "PrivateSet is set by reflection");
      Assert.IsTrue(result.GeneratorDiagnostics.Any(d => d.Id == "LSMP104" && d.GetMessage().Contains("PrivateSet")));
    }

    // Names of their own (InitRoot, InitPair): a schema pairs classes by their short names across the assemblies loaded in the process, and Structs_SameDataAsTheRuntime loads a Root and a Pair
    private const string InitModel = @"
using LsMsgPack;
using System.Runtime.Serialization;
namespace I
{
  public class Parent
  {
    public string Inherited { get; init; }
  }

  public class Limits : Parent
  {
    public int Min { get; init; }
    public int? Max { get; init; }
    public string Name { get; init; }
    public System.Collections.Generic.List<int> Steps { get; init; }
    public int Settable { get; set; }
    public int InternalInit { get; internal init; }
    public int PrivateInit { get; private init; }
    [DataMember] public int OptedIn { get; private init; }
    public virtual int Virtual { get; init; }
  }

  public class Page<T>
  {
    public T Item { get; init; }
  }

  public readonly struct Point
  {
    public int X { get; init; }
    public int Y { get; init; }
  }

  public readonly record struct InitPair(int A, string B);

  public record Person(string Name, int Age);

  public class InitRoot
  {
    public Limits Limits { get; set; }
    public Point Point { get; set; }
    public InitPair Pair { get; set; }
    public Person Person { get; set; }
    public Page<int> Page { get; set; }
    public System.Collections.Generic.List<Point> Points { get; set; }
  }

  [LsMsgPackSerializable(typeof(InitRoot))]
  public partial class Context : LsMsgPackContext { }
}";

    [TestMethod]
    public void DebugBuild_Reported()
    {
      const string model = @"
using LsMsgPack;
namespace D
{
  public class Plain { public int Number { get; set; } }
  [LsMsgPackSerializable(typeof(Plain))] public partial class First : LsMsgPackContext { }
  [LsMsgPackSerializable(typeof(Plain))] public partial class Second : LsMsgPackContext { }
}";
      GeneratorHarness.Result debug = GeneratorHarness.Run(model, optimization: OptimizationLevel.Debug);
      Assert.AreEqual(1, debug.GeneratorDiagnostics.Count(d => d.Id == "LSMP111"), "once per compilation");
      Assert.AreEqual(DiagnosticSeverity.Info, debug.GeneratorDiagnostics.First(d => d.Id == "LSMP111").Severity);

      Assert.IsFalse(GeneratorHarness.Run(model, optimization: OptimizationLevel.Release).GeneratorDiagnostics.Any(d => d.Id == "LSMP111"), "a Release build");
      Assert.IsFalse(GeneratorHarness.Run("namespace D { public class Plain { } }", optimization: OptimizationLevel.Debug).GeneratorDiagnostics.Any(d => d.Id == "LSMP111"), "nothing generated");
    }

    [TestMethod]
    public void InitOnly_ThroughUnsafeAccessors()
    {
      GeneratorHarness.Result result = GeneratorHarness.Run(InitModel);
      result.AssertCompiles();
      Assert.IsEmpty(result.CompileProblems, string.Join("\n", result.CompileProblems.Select(p => p.ToString())) + "\n" + result.AllGenerated);
      string code = result.AllGenerated;
      foreach (string setter in new[] { "set_Min", "set_Max", "set_Name", "set_Steps", "set_Inherited", "set_InternalInit", "set_OptedIn", "set_X", "set_Y", "set_A", "set_B" })
        Assert.Contains("UnsafeAccessorKind.Method, Name = \"" + setter + "\")]", code);
      Assert.Contains("(global::I.Parent o, string value);", code, "the accessor of a base class's property takes the base class");
      Assert.Contains("(ref global::I.Point o, int value);", code, "UnsafeAccessor takes a struct by reference");
      Assert.Contains("Property<global::I.Limits, int>(\"Min\", o => o.Min, (o, v) => LsMsgPackSet", code);
      Assert.Contains("StructProperty<global::I.Point, int>(\"X\", (ref global::I.Point o) => o.X, (ref global::I.Point o, int v) => LsMsgPackSet", code);
      Assert.DoesNotContain("o.Min = ", code, "does not compile outside an object initializer");

      // Left to reflection: what the UnsafeAccessor can't call, a non-public setter nothing opts in for
      Assert.DoesNotContain("set_Virtual", code);
      Assert.DoesNotContain("set_Item", code);
      Assert.DoesNotContain("set_PrivateInit", code);
      string[] reported = result.GeneratorDiagnostics.Where(d => d.Id == "LSMP104").Select(d => d.GetMessage()).ToArray();
      foreach (string name in new[] { "Virtual", "PrivateInit", "Item" })
        Assert.IsTrue(reported.Any(m => m.Contains("." + name + "'")), name + ": " + string.Join("\n", reported));
      Assert.HasCount(3, reported, string.Join("\n", reported));
    }

    [TestMethod]
    public void InitOnly_NotDependingOnNonPublicProperties()
    {
      GeneratorHarness.Result result = GeneratorHarness.Run(InitModel, msbuild: new Dictionary<string, string>() { { "LsMsgPackNonPublicProperties", "None" } });
      result.AssertCompiles();
      string code = result.AllGenerated;
      Assert.Contains("Name = \"set_Min\")]", code, "the runtime sets a public init-only setter with every option");
      Assert.Contains("Name = \"set_InternalInit\")]", code, "as an accessible setter that is not init-only");
      Assert.DoesNotContain("set_OptedIn", code, "a non-public setter: only with NonPublicProperties");
    }

    [TestMethod]
    public void InitOnly_NetStandard20_LeftToReflection()
    {
      string model = "namespace System.Runtime.CompilerServices { internal static class IsExternalInit { } }\n"
        + "namespace I { public class Limits { public int Min { get; init; } } [LsMsgPack.LsMsgPackSerializable(typeof(Limits))] public partial class Context : LsMsgPack.LsMsgPackContext { } }";
      GeneratorHarness.Result result = GeneratorHarness.Run(model, LanguageVersion.CSharp9, netStandard20: true);
      result.AssertCompiles();
      Assert.DoesNotContain("UnsafeAccessor", result.AllGenerated);
      Assert.Contains("Property<global::I.Limits, int>(\"Min\", o => o.Min, null)", result.AllGenerated);
      Assert.IsTrue(result.GeneratorDiagnostics.Any(d => d.Id == "LSMP104" && d.GetMessage().Contains("init-only")));
    }

    [TestMethod]
    public void InitOnly_SameDataAsTheRuntime()
    {
      GeneratorHarness.Result result = GeneratorHarness.Run(InitModel.Replace("namespace I", "namespace ILoaded"), assemblyName: "ILoaded");
      Assembly assembly = GeneratorHarness.Load(result);
      LsMsgPackContext context = (LsMsgPackContext)assembly.GetType("ILoaded.Context").GetProperty("Default").GetValue(null);
      Type rootType = assembly.GetType("ILoaded.InitRoot");
      Type limitsType = assembly.GetType("ILoaded.Limits");
      Type pointType = assembly.GetType("ILoaded.Point");

      object limits = Activator.CreateInstance(limitsType);
      foreach ((string name, object value) in new (string, object)[] { ("Min", 3), ("Max", (int?)9), ("Name", "n"), ("Steps", new List<int>() { 1, 2 }), ("Settable", 4), ("Virtual", 5), ("Inherited", "i"), ("OptedIn", 6) })
        limitsType.GetProperty(name).SetValue(limits, value);
      object point = Activator.CreateInstance(pointType);
      pointType.GetProperty("X").SetValue(point, 7);
      pointType.GetProperty("Y").SetValue(point, -7);
      object root = Activator.CreateInstance(rootType);
      rootType.GetProperty("Limits").SetValue(root, limits);
      rootType.GetProperty("Point").SetValue(root, point);
      rootType.GetProperty("Pair").SetValue(root, Activator.CreateInstance(assembly.GetType("ILoaded.InitPair"), 3, "three"));
      rootType.GetProperty("Person").SetValue(root, Activator.CreateInstance(assembly.GetType("ILoaded.Person"), "p", 40));
      System.Collections.IList points = (System.Collections.IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(pointType));
      points.Add(point);
      points.Add(Activator.CreateInstance(pointType));
      rootType.GetProperty("Points").SetValue(root, points);

      foreach (bool schema in new[] { false, true })
        foreach (LsMsgPack.ObjectLayout layout in new[] { LsMsgPack.ObjectLayout.Array, LsMsgPack.ObjectLayout.Map })
          foreach (bool trim in new[] { false, true })
          {
            LsMsgPackOptions options = new LsMsgPackOptions() { UseIndexedSchema = schema, ObjectLayout = layout, TrimTrailingNulls = trim, UseRegisteredContexts = false };
            LsMsgPackSerializer runtime = new LsMsgPackSerializer(options);
            options.Contexts = new[] { context };
            LsMsgPackSerializer generated = new LsMsgPackSerializer(options);
            string what = $"schema={schema} {layout} trim={trim}";
            byte[] expected = runtime.Serialize(root, rootType);
            CollectionAssert.AreEqual(expected, generated.Serialize(root, rootType), what + ": bytes");
            object read = generated.Deserialize(rootType, expected);
            CollectionAssert.AreEqual(expected, runtime.Serialize(read, rootType), what + ": values");

            object readLimits = rootType.GetProperty("Limits").GetValue(read);
            Assert.AreEqual(3, limitsType.GetProperty("Min").GetValue(readLimits), what);
            Assert.AreEqual("i", limitsType.GetProperty("Inherited").GetValue(readLimits), what);
            Assert.AreEqual(-7, pointType.GetProperty("Y").GetValue(rootType.GetProperty("Point").GetValue(read)), what);
          }
    }

    private const string PrivateModel = @"
using LsMsgPack;
using System.Runtime.Serialization;
namespace M
{
  [System.AttributeUsage(System.AttributeTargets.Property)]
  public sealed class MyIncludeAttribute : System.Attribute { }

  public class Base
  {
    [DataMember] private int BaseNumber { get; set; }
  }

  public class Plain
  {
    public int Number { get; set; }
  }

  public class Account : Base
  {
    public string Name { get; set; }
    public Plain Other { get; set; }
    [DataMember] private string Secret { get; set; }
    [MyInclude] protected int Pin { get; set; }
    [DataMember] public string Owner { get; private set; }
    [DataMember] internal string Note { get; set; }
    [DataMember] protected virtual int Virtual { get; set; }
    private string Unmarked { get; set; }
    public string PrivateSet { get; private set; }
  }

  public class Page<T>
  {
    [DataMember] private T Item { get; set; }
  }

  [LsMsgPackSerializable(typeof(Account))]
  [LsMsgPackSerializable(typeof(Page<int>))]
  public partial class Context : LsMsgPackContext { }
}";

    [TestMethod]
    public void NonPublic_Attributed_ThroughUnsafeAccessors()
    {
      GeneratorHarness.Result result = GeneratorHarness.Run(PrivateModel);
      result.AssertCompiles();
      Assert.IsEmpty(result.CompileProblems, string.Join("\n", result.CompileProblems.Select(p => p.ToString())) + "\n" + result.AllGenerated);
      string code = result.AllGenerated;
      foreach (string accessor in new[] { "get_Secret", "set_Secret", "get_Pin", "set_Pin", "set_Owner", "get_BaseNumber", "set_BaseNumber" })
        Assert.Contains("UnsafeAccessorKind.Method, Name = \"" + accessor + "\")]", code);
      Assert.Contains("private static extern string LsMsgPackGet", code);
      Assert.Contains("(global::M.Base o, int value);", code, "the accessor of a base class's property takes the base class");
      Assert.Contains("Property<global::M.Account, string>(\"Note\", o => o.Note, (o, v) => o.Note = v)", code, "internal: accessible to the generated code");
      Assert.Contains("Property<global::M.Account, string>(\"Owner\", o => o.Owner, (o, v) => LsMsgPackSet", code);
      Assert.DoesNotContain("get_Virtual", code, "virtual: the runtime calls the override");
      Assert.DoesNotContain("get_Item", code, "generic classes need .NET 9");
      Assert.DoesNotContain("Unmarked", code, "not attributed");
      Assert.DoesNotContain("set_PrivateSet", code, "not attributed");
      Assert.Contains("NonPublicProperties | global::System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicConstructors | global::System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.NonPublicConstructors, typeof(global::M.Account))", code);
      Assert.Contains("DynamicallyAccessedMemberTypes.PublicProperties | global::System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicConstructors | global::System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.NonPublicConstructors, typeof(global::M.Plain))", code,
        "a type without non-public properties keeps its public ones only");
      Assert.IsTrue(result.GeneratorDiagnostics.Any(d => d.Id == "LSMP104" && d.GetMessage().Contains("Page<int>.Item")), "set by reflection");
      Assert.IsFalse(result.GeneratorDiagnostics.Any(d => d.Id == "LSMP104" && d.GetMessage().Contains("Secret")));
    }

    private const string StructModel = @"
using LsMsgPack;
using System.Collections.Generic;
using System.Runtime.Serialization;
namespace S
{
  public struct Vec
  {
    public float X { get; set; }
    public float Y { get; set; }
    public float Sum => X + Y;
    [DataMember] private int Hidden { get; set; }
    public int? Maybe { get; set; }
  }

  public struct Counter
  {
    public Counter() { Count = 1; }
    public int Count { get; set; }
  }

  public readonly record struct Pair(int A, string B);

  public class Root
  {
    public Vec V { get; set; }
    public Counter C { get; set; }
    public Pair P { get; set; }
    public List<Vec> Path { get; set; }
    public Vec? Target { get; set; }
  }

  [LsMsgPackSerializable(typeof(Root))]
  public partial class Context : LsMsgPackContext { }
}";

    [TestMethod]
    public void Structs_ByReference()
    {
      GeneratorHarness.Result result = GeneratorHarness.Run(StructModel);
      result.AssertCompiles();
      Assert.IsEmpty(result.CompileProblems, string.Join("\n", result.CompileProblems.Select(p => p.ToString())) + "\n" + result.AllGenerated);
      string code = result.AllGenerated;
      Assert.Contains("Struct<global::S.Vec>(null, new LsMsgPackCode", code, "no declared constructor: read into its default");
      Assert.Contains("StructProperty<global::S.Vec, float>(\"Sum\", (ref global::S.Vec o) => o.Sum, null)", code);
      Assert.Contains("private static extern int LsMsgPackGet", code);
      Assert.Contains("(ref global::S.Vec o);", code, "UnsafeAccessor takes a struct by reference");
      Assert.Contains("(ref global::S.Vec o, int value);", code);
      Assert.Contains("(ref global::S.Vec o) => LsMsgPackGet", code);
      Assert.Contains("Struct<global::S.Counter>(() => new global::S.Counter(), new LsMsgPackCode", code, "a declared parameterless constructor");
      Assert.Contains("StructProperty<global::S.Pair, int>(\"A\", (ref global::S.Pair o) => o.A, (ref global::S.Pair o, int v) => LsMsgPackSet", code, "init-only: through an UnsafeAccessor");
      Assert.IsFalse(result.GeneratorDiagnostics.Any(d => d.Id == "LSMP104" && d.GetMessage().Contains("Pair")), "not set by reflection");
      Assert.Contains("GeneratedStructCode<global::S.Vec>", code);
      Assert.Contains("Nullable<global::S.Vec>()", code);
      Assert.Contains("List<global::S.Vec>()", code);

      // Compiled for .NET Standard 2.0 in C# 7.3 (without what needs later versions: declared struct constructors, records): explicitly typed ref lambdas, no UnsafeAccessor
      // The verbatim model has the line endings of the checkout (CRLF on Windows)
      string model = StructModel.Replace("\r\n", "\n").Replace("    public Counter() { Count = 1; }\n", "").Replace("  public readonly record struct Pair(int A, string B);\n", "").Replace("    public Pair P { get; set; }\n", "");
      GeneratorHarness.Result old = GeneratorHarness.Run(model, LanguageVersion.CSharp7_3, netStandard20: true);
      old.AssertCompiles();
      Assert.DoesNotContain("UnsafeAccessor", old.AllGenerated);
    }

    [TestMethod]
    public void Structs_SameDataAsTheRuntime()
    {
      GeneratorHarness.Result result = GeneratorHarness.Run(StructModel.Replace("namespace S", "namespace SLoaded"), assemblyName: "SLoaded");
      Assembly assembly = GeneratorHarness.Load(result);
      LsMsgPackContext context = (LsMsgPackContext)assembly.GetType("SLoaded.Context").GetProperty("Default").GetValue(null);
      Type rootType = assembly.GetType("SLoaded.Root");
      Type vecType = assembly.GetType("SLoaded.Vec");
      object vec = Activator.CreateInstance(vecType);
      vecType.GetProperty("X").SetValue(vec, 1.5f);
      vecType.GetProperty("Y").SetValue(vec, -2f);
      vecType.GetProperty("Maybe").SetValue(vec, (int?)7);
      object root = Activator.CreateInstance(rootType);
      rootType.GetProperty("V").SetValue(root, vec);
      rootType.GetProperty("Target").SetValue(root, vec);
      rootType.GetProperty("P").SetValue(root, Activator.CreateInstance(assembly.GetType("SLoaded.Pair"), 3, "three"));
      System.Collections.IList path = (System.Collections.IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(vecType));
      path.Add(vec);
      path.Add(Activator.CreateInstance(vecType));
      rootType.GetProperty("Path").SetValue(root, path);

      foreach (bool schema in new[] { false, true })
        foreach (LsMsgPack.ObjectLayout layout in new[] { LsMsgPack.ObjectLayout.Array, LsMsgPack.ObjectLayout.Map })
          foreach (bool trim in new[] { false, true })
          {
            LsMsgPackOptions options = new LsMsgPackOptions() { UseIndexedSchema = schema, ObjectLayout = layout, TrimTrailingNulls = trim, UseRegisteredContexts = false };
            LsMsgPackSerializer runtime = new LsMsgPackSerializer(options);
            options.Contexts = new[] { context };
            LsMsgPackSerializer generated = new LsMsgPackSerializer(options);
            string what = $"schema={schema} {layout} trim={trim}";
            byte[] expected = runtime.Serialize(root, rootType);
            CollectionAssert.AreEqual(expected, generated.Serialize(root, rootType), what + ": bytes");
            // Against the runtime's reading: not always the original (Counter's constructor sets Count, which trimming may leave out)
            CollectionAssert.AreEqual(runtime.Serialize(runtime.Deserialize(rootType, expected), rootType), runtime.Serialize(generated.Deserialize(rootType, expected), rootType), what + ": values");
          }
    }

    [TestMethod]
    public void NonPublic_All_ByMsBuildProperty()
    {
      GeneratorHarness.Result result = GeneratorHarness.Run(PrivateModel, msbuild: new Dictionary<string, string>() { { "LsMsgPackNonPublicProperties", "All" } });
      result.AssertCompiles();
      string code = result.AllGenerated;
      foreach (string accessor in new[] { "get_Unmarked", "set_Unmarked", "set_PrivateSet", "get_Secret" })
        Assert.Contains("Name = \"" + accessor + "\")]", code);
    }

    [TestMethod]
    public void NonPublic_None_ByTheAssemblyAttribute()
    {
      GeneratorHarness.Result result = GeneratorHarness.Run(PrivateModel.Replace("namespace M", "[assembly: LsMsgPack.LsMsgPackGenerate(NonPublicProperties = LsMsgPack.TypeResolving.Filters.NonPublicProperties.None)]\nnamespace M"),
        msbuild: new Dictionary<string, string>() { { "LsMsgPackNonPublicProperties", "All" } });
      result.AssertCompiles();
      string code = result.AllGenerated;
      Assert.DoesNotContain("UnsafeAccessor", code);
      Assert.DoesNotContain("Secret", code);
      Assert.DoesNotContain("NonPublicProperties", code);
    }

    [TestMethod]
    public void NonPublic_NetStandard20_LeftToReflection()
    {
      GeneratorHarness.Result result = GeneratorHarness.Run(PrivateModel.Replace("public class Page<T>", "public class Page<T> where T : struct"), LanguageVersion.CSharp7_3, netStandard20: true);
      result.AssertCompiles();
      string code = result.AllGenerated;
      Assert.DoesNotContain("UnsafeAccessor", code);
      Assert.Contains("Property<global::M.Account, string>(\"Note\", o => o.Note, (o, v) => o.Note = v)", code);
      Assert.DoesNotContain("\"Secret\", o", code, "the runtime reads it by reflection");
      Assert.IsTrue(result.GeneratorDiagnostics.Any(d => d.Id == "LSMP104" && d.GetMessage().Contains("Secret")));
    }

    [TestMethod]
    public void NonPublic_RecordsAndExplicitImplementations_Never()
    {
      GeneratorHarness.Result result = GeneratorHarness.Run(@"
using LsMsgPack;
namespace M
{
  public interface IFace { int Face { get; set; } }

  public record Rec(string Name) : IFace
  {
    private int Hidden { get; set; }
    int IFace.Face { get; set; }
  }

  [LsMsgPackSerializable(typeof(Rec))]
  public partial class Context : LsMsgPackContext { }
}", msbuild: new Dictionary<string, string>() { { "LsMsgPackNonPublicProperties", "All" } });
      result.AssertCompiles();
      string code = result.AllGenerated;
      Assert.Contains("Name = \"get_Hidden\")]", code);
      Assert.DoesNotContain("EqualityContract", code);
      Assert.DoesNotContain("Face", code);
    }

    [TestMethod]
    public void ParseNonPublic()
    {
      Assert.AreEqual(0, LsMsgPackGenerator.ParseNonPublic(" none ", 1));
      Assert.AreEqual(1, LsMsgPackGenerator.ParseNonPublic("Attributed", 0));
      Assert.AreEqual(2, LsMsgPackGenerator.ParseNonPublic("ALL", 1));
      Assert.AreEqual(1, LsMsgPackGenerator.ParseNonPublic("nonsense", 1));
    }

    private const string FieldModel = @"
using LsMsgPack;
using System;
using System.Collections.Generic;
using System.Runtime.Serialization;
namespace F
{
  public class Base
  {
    [DataMember] public int Shared { get; set; }
    [DataMember] protected string _baseNote;
    public int BasePlain;
  }

  public class Item : Base
  {
    public string Plain;
    [DataMember] public Guid Opted;
    [DataMember] private int _secret;
    [DataMember] public readonly List<int> Filled = new List<int>();
    [DataMember] public readonly int Fixed = 3;
    [DataMember] public new string Shared;
    [NonSerialized, DataMember] public int Skipped;
    public static int StaticField;
    public const int Constant = 1;
    public event EventHandler Changed;
    public string Title { get; set; }
    private int _unmarked;
  }

  public struct Point
  {
    public float X;
    [DataMember] public float Y;
    [DataMember] private int _tag;
  }

  public class Page<T>
  {
    [DataMember] private T _item;
  }

  public class Holder
  {
    public Item Item { get; set; }
    public Point Point { get; set; }
    public Page<int> Page { get; set; }
  }

  [LsMsgPackSerializable(typeof(Holder))]
  public partial class Context : LsMsgPackContext { }
}";

    /// <summary>
    /// The default (SerializedFields.Attributed, the runtime's default): fields with an opt-in attribute, public or not, private ones through UnsafeAccessor (a field by reference);
    /// readonly fields without a setter; never static, const, event or compiler-generated fields.
    /// </summary>
    [TestMethod]
    public void Fields_Attributed_ByDefault()
    {
      GeneratorHarness.Result result = GeneratorHarness.Run(FieldModel);
      result.AssertCompiles();
      Assert.IsEmpty(result.CompileProblems, string.Join("\n", result.CompileProblems.Select(p => p.ToString())) + "\n" + result.AllGenerated);
      string code = result.AllGenerated;
      Assert.Contains("Property<global::F.Item, global::System.Guid>(\"Opted\", o => o.Opted, (o, v) => o.Opted = v)", code);
      Assert.Contains("[global::System.Runtime.CompilerServices.UnsafeAccessor(global::System.Runtime.CompilerServices.UnsafeAccessorKind.Field, Name = \"_secret\")]", code);
      Assert.Contains("private static extern ref int LsMsgPackField", code);
      Assert.Contains("Property<global::F.Item, int>(\"_secret\", o => LsMsgPackField", code);
      Assert.Contains("Property<global::F.Item, int>(\"Fixed\", o => o.Fixed, null)", code, "a readonly field is never set behind the type's back");
      Assert.Contains("Property<global::F.Item, global::System.Collections.Generic.List<int>>(\"Filled\", o => o.Filled, null)", code);
      Assert.Contains("Property<global::F.Base, string>(\"_baseNote\", o => LsMsgPackField", code, "protected: through an UnsafeAccessor taking the base class");
      Assert.Contains("(global::F.Base o);", code);
      Assert.Contains("StructProperty<global::F.Point, int>(\"_tag\", (ref global::F.Point o) => LsMsgPackField", code);
      Assert.Contains("(ref global::F.Point o);", code, "a struct's field accessor takes it by reference");
      Assert.Contains("(ref global::F.Point o, float v) => o.Y = v", code);
      foreach (string left in new[] { "\"Plain\"", "\"BasePlain\"", "\"X\"", "StaticField", "Constant", "Changed", "_unmarked", "k__BackingField" })
        Assert.DoesNotContain(left, code, left);
      Assert.DoesNotContain("\"_item\", o", code, "a field of a generic class: no UnsafeAccessor before .NET 9, the runtime reads it");
      Assert.Contains("\"Skipped\"", code, "[NonSerialized] is left out by a runtime filter: described");
      Assert.Contains("PublicFields | global::System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.NonPublicFields | global::System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicConstructors | global::System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.NonPublicConstructors, typeof(global::F.Item))", code);
      Assert.Contains("PublicProperties | global::System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.NonPublicFields | global::System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicConstructors | global::System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.NonPublicConstructors, typeof(global::F.Page<int>))", code,
        "the generic class's private field: not described (UnsafeAccessor), but kept for the runtime's reflection");
      Assert.Contains("PublicProperties | global::System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicConstructors | global::System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.NonPublicConstructors, typeof(global::F.Holder))", code);
    }

    /// <summary>
    /// The members of the generated writer and reader in the runtime's order (FullPropertyInfo.GetMembers): the properties, then the fields, each the class's own first;
    /// a derived member hides a base member of the same name whatever its kind (Item.Shared, a field, hides Base.Shared, a property). Unrolled: what the default static filters keep.
    /// </summary>
    [TestMethod]
    public void Fields_OrderHidingAndUnrolled()
    {
      GeneratorHarness.Result result = GeneratorHarness.Run(FieldModel);
      string code = result.AllGenerated;
      string item = code.Substring(code.IndexOf("GeneratedObjectCode<global::F.Item>", StringComparison.Ordinal));
      item = item.Substring(0, item.IndexOf("}, new int[]", StringComparison.Ordinal) + 40);
      string[] members = item.Split('\n').Where(l => l.Contains("new global::LsMsgPack.Generated.GeneratedMember(")).Select(l => l.Substring(l.IndexOf("typeof(", StringComparison.Ordinal) + 7)).Select(l => l.Substring(0, l.IndexOf(',', l.IndexOf('"')))).ToArray();
      CollectionAssert.AreEqual(new[] { "global::F.Item), \"Title\"", "global::F.Item), \"Opted\"", "global::F.Item), \"Filled\"", "global::F.Item), \"Fixed\"", "global::F.Item), \"Shared\"", "global::F.Item), \"Skipped\"", "global::F.Item), \"_secret\"", "global::F.Base), \"_baseNote\"" }, members,
        string.Join("\n", members));
      Assert.Contains("}, new int[] { 0, 1, 2, 3, 4, 6, 7 }", item, "Skipped: [NonSerialized]");
    }

    /// <summary>
    /// FilterShouldSerialize finds the ShouldSerialize{Name}() methods by name: each is kept by a DynamicDependency, the methods that do not fit are not.
    /// </summary>
    [TestMethod]
    public void Converters_TheSurrogateIsDescribed()
    {
      GeneratorHarness.Result result = GeneratorHarness.Run(@"
using LsMsgPack;
using LsMsgPack.Converters;

namespace Conv
{
  [MsgPackConverter(typeof(MoneyConverter))]
  public sealed class Money
  {
    public decimal Amount { get; set; }
    public Secret Hidden { get; set; }
  }

  public class Secret { public int Code { get; set; } }

  public class MoneyDto { public string Text { get; set; } }

  public sealed class MoneyConverter : MsgPackConverter<Money, MoneyDto>
  {
    public override MoneyDto ToSurrogate(Money value) { return new MoneyDto { Text = value.Amount.ToString() }; }
    public override Money FromSurrogate(MoneyDto surrogate) { return new Money { Amount = decimal.Parse(surrogate.Text) }; }
  }

  public class Order
  {
    public Money Total { get; set; }
  }

  [LsMsgPackSerializable(typeof(Order))]
  public partial class ConvMsgPackContext : LsMsgPackContext { }
}");
      result.AssertCompiles();
      string code = result.AllGenerated;
      Assert.Contains("Boxed<global::Conv.Money>()", code, "the converted type is only listed");
      Assert.Contains("global::Conv.MoneyDto", code, "the surrogate is described");
      Assert.DoesNotContain("global::Conv.Secret", code, "the converted type's members are not walked");
    }

    /// <summary>
    /// Converters of the options, as far as the code shows them: declared classes (unless an attribute names them) and converters created with new (also constructed generic ones).
    /// Their surrogates are described, the converted types too (for options without them).
    /// </summary>
    [TestMethod]
    public void Converters_OfTheOptions_TheSurrogatesAreDescribed()
    {
      GeneratorHarness.Result result = GeneratorHarness.Run(@"
using System.Collections.Generic;
using LsMsgPack;
using LsMsgPack.Converters;

namespace Conv
{
  public class Money { public decimal Amount { get; set; } }
  public class MoneyDto { public string Text { get; set; } }
  public sealed class MoneyConverter : MsgPackConverter<Money, MoneyDto>
  {
    public override MoneyDto ToSurrogate(Money value) { return new MoneyDto(); }
    public override Money FromSurrogate(MoneyDto surrogate) { return new Money(); }
  }

  public class Tag { public string Value { get; set; } }
  public class NameDto { public string Name { get; set; } }
  public sealed class ByName<T> : MsgPackConverter<T, NameDto> where T : class, new()
  {
    public override NameDto ToSurrogate(T value) { return new NameDto(); }
    public override T FromSurrogate(NameDto surrogate) { return new T(); }
  }

  public class Secret { public int Code { get; set; } }
  public class SecretDto { public string Text { get; set; } }
  public sealed class SecretConverter : MsgPackConverter<Secret, SecretDto>
  {
    public override SecretDto ToSurrogate(Secret value) { return new SecretDto(); }
    public override Secret FromSurrogate(SecretDto surrogate) { return new Secret(); }
  }
  public class Elsewhere { [MsgPackConverter(typeof(SecretConverter))] public Secret Hidden { get; set; } }

  public static class Setup
  {
    public static MsgPackConverter[] Converters() { return new MsgPackConverter[] { new ByName<Tag>() }; }
  }

  public class Order
  {
    public Money Total { get; set; }
    public List<Tag> Tags { get; set; }
    public Secret Plain { get; set; }
  }

  [LsMsgPackSerializable(typeof(Order))]
  public partial class ConvMsgPackContext : LsMsgPackContext { }
}");
      result.AssertCompiles();
      string code = result.AllGenerated;
      Assert.Contains("global::Conv.MoneyDto", code, "a declared converter: the surrogate is described");
      Assert.Contains("global::Conv.NameDto", code, "a created generic converter: the surrogate is described");
      Assert.Contains("Property<global::Conv.Money, decimal>", code, "the converted type is described as usual");
      Assert.DoesNotContain("global::Conv.SecretDto", code, "a converter an attribute names is that attribute's");
    }

    /// <summary>
    /// The converters are found per file (only type names bound): an edit without converters leaves the output cached, a converter created in another file changes it.
    /// </summary>
    [TestMethod]
    public void Converters_OfTheOptions_Incremental()
    {
      const string models = @"
using LsMsgPack;
using LsMsgPack.Converters;
namespace Conv
{
  public class Money { public decimal Amount { get; set; } }
  public class MoneyDto { public string Text { get; set; } }
  [MsgPackConverter(typeof(MoneyConverter))]
  public class Elsewhere { }
  public sealed class MoneyConverter : MsgPackConverter<Money, MoneyDto>
  {
    public override MoneyDto ToSurrogate(Money value) { return new MoneyDto(); }
    public override Money FromSurrogate(MoneyDto surrogate) { return new Money(); }
  }
  public class Order { public Money Total { get; set; } }
  [LsMsgPackSerializable(typeof(Order))]
  public partial class ConvMsgPackContext : LsMsgPackContext { }
}";
      CSharpParseOptions parse = new CSharpParseOptions(LanguageVersion.Latest);
      SyntaxTree setup = CSharpSyntaxTree.ParseText("namespace Conv { public static class Setup { public static object Make() { return new object(); } } }", parse, "Setup.cs");
      CSharpCompilation compilation = CSharpCompilation.Create("TestModels", new[] { CSharpSyntaxTree.ParseText(models, parse, "Model.cs"), setup },
        GeneratorHarness.Net8References(), new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
      GeneratorDriver driver = CSharpGeneratorDriver.Create(new[] { new LsMsgPackGenerator().AsSourceGenerator() }, parseOptions: parse,
        driverOptions: new GeneratorDriverOptions(IncrementalGeneratorOutputKind.None, trackIncrementalGeneratorSteps: true));
      driver = driver.RunGenerators(compilation);
      string before = string.Concat(driver.GetRunResult().Results[0].GeneratedSources.Select(g => g.SourceText.ToString()));
      Assert.DoesNotContain("global::Conv.MoneyDto", before, "named by an attribute only: not the options'");

      CSharpCompilation edited = compilation.ReplaceSyntaxTree(setup, CSharpSyntaxTree.ParseText(
        "namespace Conv { public static class Setup { public static object Make() { return new System.Text.StringBuilder(); } } }", parse, "Setup.cs"));
      driver = driver.RunGenerators(edited);
      IncrementalStepRunReason[] reasons = driver.GetRunResult().Results[0].TrackedOutputSteps.SelectMany(step => step.Value).SelectMany(run => run.Outputs).Select(o => o.Reason).ToArray();
      Assert.IsNotEmpty(reasons);
      Assert.IsTrue(reasons.All(r => r == IncrementalStepRunReason.Cached || r == IncrementalStepRunReason.Unchanged), string.Join(", ", reasons));

      CSharpCompilation created = edited.ReplaceSyntaxTree(edited.SyntaxTrees.Last(), CSharpSyntaxTree.ParseText(
        "namespace Conv { public static class Setup { public static object Make() { return new MoneyConverter(); } } }", parse, "Setup.cs"));
      driver = driver.RunGenerators(created);
      string after = string.Concat(driver.GetRunResult().Results[0].GeneratedSources.Select(g => g.SourceText.ToString()));
      Assert.Contains("global::Conv.MoneyDto", after, "created with new: the options'");
    }

    [TestMethod]
    public void Converters_OnAMember_TheRuntimeWritesIt()
    {
      GeneratorHarness.Result result = GeneratorHarness.Run(@"
using System;
using LsMsgPack;
using LsMsgPack.Converters;

namespace ConvMember
{
  public class StampDto { public long Ticks { get; set; } }

  public sealed class StampConverter : MsgPackConverter<DateTime, StampDto>
  {
    public override StampDto ToSurrogate(DateTime value) { return new StampDto { Ticks = value.Ticks }; }
    public override DateTime FromSurrogate(StampDto surrogate) { return new DateTime(surrogate.Ticks, DateTimeKind.Utc); }
  }

  public class Order
  {
    [MsgPackConverter(typeof(StampConverter))]
    public DateTime Stamped { get; set; }
    [MsgPackConverter(typeof(StampConverter))]
    public DateTime? Maybe { get; set; }
    public DateTime Plain { get; set; }
  }

  [LsMsgPackSerializable(typeof(Order))]
  public partial class ConvMemberMsgPackContext : LsMsgPackContext { }
}");
      result.AssertCompiles();
      string code = result.AllGenerated;
      Assert.Contains("\"Stamped\", typeof(global::System.DateTime), global::LsMsgPack.Generated.GeneratedKind.None", code, "the runtime's handler (the converter) writes and reads it");
      Assert.Contains("\"Maybe\", typeof(global::System.DateTime?), global::LsMsgPack.Generated.GeneratedKind.None", code);
      Assert.Contains("\"Plain\", typeof(global::System.DateTime), global::LsMsgPack.Generated.GeneratedKind.DateTime", code);
      Assert.Contains("global::ConvMember.StampDto", code, "the surrogate is described");
    }

    /// <summary>
    /// A class with an extension data member (docs/ExtensionData.md) is written and read by the runtime: no members for the generated code, the accessors stay (NativeAOT),
    /// MsgPackExtensionData is not described, the types its other properties reach are.
    /// </summary>
    [TestMethod]
    public void ExtensionData_TheRuntimeWritesTheClass()
    {
      GeneratorHarness.Result result = GeneratorHarness.Run(@"
using System.Collections.Generic;
using LsMsgPack;

namespace Kept
{
  public class Address { public string Street { get; set; } }

  public class Order
  {
    public string Customer { get; set; }
    public Address ShipTo { get; set; }
    public MsgPackExtensionData Extra { get; set; }
  }

  public class Invoice
  {
    public string Number { get; set; }
    [MsgPackExtensionData]
    public Dictionary<string, object> Extra { get; set; }
  }

  [LsMsgPackSerializable(typeof(Order))]
  [LsMsgPackSerializable(typeof(Invoice))]
  public partial class KeptMsgPackContext : LsMsgPackContext { }
}");
      result.AssertCompiles();
      string code = result.AllGenerated;
      Assert.Contains("\"Street\", typeof(", code, "a class without extension data gets its members");
      Assert.DoesNotContain("\"Customer\", typeof(", code, "the runtime writes the class with extension data");
      Assert.DoesNotContain("\"Number\", typeof(", code);
      Assert.Contains("\"Extra\"", code, "the accessors of the extension data member are generated");
      Assert.DoesNotContain("typeof(global::LsMsgPack.MsgPackExtensionData)", code, "the container is not a model");
    }

    [TestMethod]
    public void Converters_Binary_NothingToDescribe()
    {
      GeneratorHarness.Result result = GeneratorHarness.Run(@"
using LsMsgPack;
using LsMsgPack.Converters;

namespace Blits
{
  [MsgPackConverter(typeof(BlitConverter<Pixel>))]
  public struct Pixel { public byte R; public byte G; public byte B; public Secret Hidden { get { return null; } } }

  public class Secret { public int Code { get; set; } }

  public struct Sample { public float A; public int B; }

  public class Image
  {
    public Pixel Corner { get; set; }
    [MsgPackConverter(typeof(BlitArrayConverter<Sample>))]
    public Sample[] Samples { get; set; }
  }

  [LsMsgPackSerializable(typeof(Image))]
  public partial class BlitsMsgPackContext : LsMsgPackContext { }
}");
      result.AssertCompiles();
      string code = result.AllGenerated;
      Assert.Contains("Boxed<global::Blits.Pixel>()", code, "the converted struct is only listed");
      Assert.DoesNotContain("global::Blits.Secret", code, "its members are not walked");
      Assert.Contains("\"Samples\", typeof(global::Blits.Sample[]), global::LsMsgPack.Generated.GeneratedKind.None", code, "the member's converter writes it");
      Assert.DoesNotContain("BulkArray<global::Blits.Sample>", code);
    }

    [TestMethod]
    public void ShouldSerializeMethods_Kept()
    {
      GeneratorHarness.Result result = GeneratorHarness.Run(@"
[assembly: LsMsgPack.LsMsgPackGenerate(Include = LsMsgPack.LsMsgPackInclude.AllTypes)]
namespace S
{
  public class Discount
  {
    public decimal Percentage { get; set; }
    public Group Group { get; set; }
    public bool ShouldSerializeGroup() { return false; }
    public static bool ShouldSerializePercentage() { return true; }
    public bool ShouldSerializeWith(int x) { return false; }
    private bool ShouldSerializeHidden() { return false; }
    public int ShouldSerializeNumber() { return 0; }
  }

  public class Group
  {
    public string Name { get; set; }
  }
}");
      result.AssertCompiles();
      string code = result.AllGenerated;
      Assert.Contains("[global::System.Diagnostics.CodeAnalysis.DynamicDependency(\"ShouldSerializeGroup()\", typeof(global::S.Discount))]", code);
      Assert.Contains("[global::System.Diagnostics.CodeAnalysis.DynamicDependency(\"ShouldSerializePercentage()\", typeof(global::S.Discount))]", code);
      foreach (string left in new[] { "ShouldSerializeWith", "ShouldSerializeHidden", "ShouldSerializeNumber" })
        Assert.DoesNotContain(left, code, left);
      Assert.DoesNotContain("typeof(global::S.Group))]\n        [global::System.Diagnostics.CodeAnalysis.DynamicDependency(\"ShouldSerialize", code.Replace("\r\n", "\n"), "Group has none");
    }

    [TestMethod]
    public void Fields_Public_ByMsBuildProperty()
    {
      GeneratorHarness.Result result = GeneratorHarness.Run(FieldModel, msbuild: new Dictionary<string, string>() { { "LsMsgPackFields", "Public" } });
      result.AssertCompiles();
      string code = result.AllGenerated;
      Assert.Contains("Property<global::F.Item, string>(\"Plain\", o => o.Plain, (o, v) => o.Plain = v)", code);
      Assert.Contains("\"BasePlain\"", code);
      Assert.Contains("StructProperty<global::F.Point, float>(\"X\"", code);
      Assert.DoesNotContain("_unmarked", code, "non-public: only attributed ones");
      Assert.Contains("\"_secret\"", code);
    }

    [TestMethod]
    public void Fields_All_And_None()
    {
      GeneratorHarness.Result all = GeneratorHarness.Run(FieldModel.Replace("namespace F", "[assembly: LsMsgPack.LsMsgPackGenerate(Fields = LsMsgPack.TypeResolving.Filters.SerializedFields.All)]\nnamespace F"),
        msbuild: new Dictionary<string, string>() { { "LsMsgPackFields", "None" } });
      all.AssertCompiles();
      Assert.Contains("Name = \"_unmarked\")]", all.AllGenerated, "the assembly attribute wins");
      foreach (string left in new[] { "StaticField", "Constant", "\"Changed\"", "k__BackingField" })
        Assert.DoesNotContain(left, all.AllGenerated, left);

      GeneratorHarness.Result none = GeneratorHarness.Run(FieldModel, msbuild: new Dictionary<string, string>() { { "LsMsgPackFields", "None" } });
      none.AssertCompiles();
      Assert.Contains(" = ((global::F.Base)o).Shared;", none.AllGenerated, "Item's field Shared (not serialized) hides the property of the base class in C#");
      foreach (string left in new[] { "\"Opted\"", "_secret", "UnsafeAccessorKind.Field", "NonPublicFields" })
        Assert.DoesNotContain(left, none.AllGenerated, left);
      Assert.Contains("PublicFields | global::System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicConstructors | global::System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.NonPublicConstructors, typeof(global::F.Item))", none.AllGenerated,
        "public fields are kept whatever the mode (as public properties), a runtime with other options finds them");
    }

    [TestMethod]
    public void Fields_NetStandard20_LeftToReflection()
    {
      GeneratorHarness.Result result = GeneratorHarness.Run(FieldModel.Replace("    public event EventHandler Changed;\n", "").Replace("    public event EventHandler Changed;\r\n", ""), LanguageVersion.CSharp7_3, netStandard20: true);
      result.AssertCompiles();
      string code = result.AllGenerated;
      Assert.DoesNotContain("UnsafeAccessor", code);
      Assert.Contains("Property<global::F.Item, global::System.Guid>(\"Opted\", o => o.Opted, (o, v) => o.Opted = v)", code);
      Assert.DoesNotContain("\"_secret\", o", code, "the runtime reads it by reflection");
    }

    private const string VisualBasicModel = @"
Imports System
Imports System.Runtime.Serialization
Namespace VbModels
  Public Class Model
    Public Property Auto As Integer
    Public Field As Integer
    Private _private As Integer
    <DataMember> Private _secret As Integer
    Public Event Changed As EventHandler
    Public WithEvents Source As Model
    Public Function Counter() As Integer
      Static count As Integer
      count += 1
      Return count + _private + _secret
    End Function
    Public Function CounterInit() As Integer
      Static started As Integer = 5
      started += 1
      Return started
    End Function
  End Class
End Namespace
";

    /// <summary>
    /// A VB library's fields (LsMsgPack.AnalyzerTests' FieldTests.VisualBasic_SameFieldsAsTheRuntime checks the runtime): the [CompilerGenerated] ones (auto-property <c>_Auto</c>, event
    /// <c>ChangedEvent</c>, WithEvents <c>_Source</c>) and those of Static locals (<c>$STATIC$Counter$2008$count</c>, <c>...$Init</c>: not marked, compiler names with $) are never candidates.
    /// A C# project imports only the public and protected members of a reference (the private fields are left to the runtime's reflection): the rules are compared on all of them.
    /// </summary>
    [TestMethod]
    public void Fields_VisualBasic_CompilerFieldsLeftOut()
    {
      MetadataReference[] vbRuntime = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")).Split(System.IO.Path.PathSeparator)
        .Where(p => System.IO.Path.GetFileName(p).StartsWith("Microsoft.VisualBasic", StringComparison.Ordinal)).Select(p => (MetadataReference)MetadataReference.CreateFromFile(p)).ToArray();
      Microsoft.CodeAnalysis.VisualBasic.VisualBasicCompilation vb = Microsoft.CodeAnalysis.VisualBasic.VisualBasicCompilation.Create("VbModels",
        new[] { Microsoft.CodeAnalysis.VisualBasic.VisualBasicSyntaxTree.ParseText(VisualBasicModel) }, GeneratorHarness.Net8References().Concat(vbRuntime),
        new Microsoft.CodeAnalysis.VisualBasic.VisualBasicCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
      MetadataReference image;
      using (System.IO.MemoryStream stream = new System.IO.MemoryStream())
      {
        Microsoft.CodeAnalysis.Emit.EmitResult emitted = vb.Emit(stream);
        Assert.IsTrue(emitted.Success, string.Join("\n", emitted.Diagnostics));
        image = MetadataReference.CreateFromImage(stream.ToArray());
      }

      CSharpCompilation all = CSharpCompilation.Create("VbUser", new SyntaxTree[0], GeneratorHarness.Net8References().Concat(vbRuntime).Concat(new[] { image }),
        new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary).WithMetadataImportOptions(MetadataImportOptions.All));
      IFieldSymbol[] fields = all.GetTypeByMetadataName("VbModels.Model").GetMembers().OfType<IFieldSymbol>().ToArray();
      foreach (string generated in new[] { "_Auto", "ChangedEvent", "_Source", "$STATIC$Counter$2008$count", "$STATIC$CounterInit$2008$started$Init" })
        Assert.Contains(generated, fields.Select(f => f.Name).ToArray(), "the fields VB generates (the test's premise)");
      CollectionAssert.AreEqual(new[] { "_secret" }, fields.Where(f => MemberRules.IsFieldCandidate(f, MemberRules.FieldsAttributed)).Select(f => f.Name).ToArray(), "Attributed");
      CollectionAssert.AreEqual(new[] { "Field", "_secret" }, fields.Where(f => MemberRules.IsFieldCandidate(f, MemberRules.FieldsPublic)).Select(f => f.Name).ToArray(), "Public");
      CollectionAssert.AreEqual(new[] { "Field", "_private", "_secret" }, fields.Where(f => MemberRules.IsFieldCandidate(f, MemberRules.FieldsAll)).Select(f => f.Name).ToArray(), "All");

      GeneratorHarness.Result result = GeneratorHarness.Run(@"
[assembly: LsMsgPack.LsMsgPackGenerate(Fields = LsMsgPack.TypeResolving.Filters.SerializedFields.All)]
namespace U
{
  [LsMsgPack.LsMsgPackSerializable(typeof(VbModels.Model))]
  public partial class Context : LsMsgPack.LsMsgPackContext { }
}", references: vbRuntime.Concat(new[] { image }));
      result.AssertCompiles();
      string code = result.AllGenerated;
      Assert.Contains("Property<global::VbModels.Model, int>(\"Field\", o => o.Field, (o, v) => o.Field = v)", code);
      Assert.Contains("\"Auto\"", code);
      foreach (string left in new[] { "$STATIC$", "_Auto", "ChangedEvent", "_Source", "_private", "_secret" })
        Assert.DoesNotContain(left, code, left + ": private fields of another assembly are not imported, the runtime reads them");
    }

    /// <summary>
    /// Framework structs whose state is their public fields (System.Numerics.Vector3...): always written by them, so described as structs with field accessors (typed, by reference, NativeAOT keeps their fields).
    /// </summary>
    [TestMethod]
    public void FieldStructs_DescribedByTheirFields()
    {
      GeneratorHarness.Result result = GeneratorHarness.Run(@"
using LsMsgPack;
using System.Numerics;
namespace V
{
  public class Body
  {
    public Vector3 Position { get; set; }
    public Quaternion Rotation { get; set; }
    public Plane Ground { get; set; }
    public (int, string) Pair { get; set; }
  }

  [LsMsgPackSerializable(typeof(Body))]
  public partial class Context : LsMsgPackContext { }
}", msbuild: new Dictionary<string, string>() { { "LsMsgPackFields", "None" } });
      result.AssertCompiles();
      Assert.IsEmpty(result.CompileProblems, string.Join("\n", result.CompileProblems.Select(p => p.ToString())) + "\n" + result.AllGenerated);
      string code = result.AllGenerated;
      Assert.Contains("Struct<global::System.Numerics.Vector3>(null, new LsMsgPackCode", code, "whatever the fields mode");
      Assert.Contains("StructProperty<global::System.Numerics.Vector3, float>(\"X\", (ref global::System.Numerics.Vector3 o) => o.X, (ref global::System.Numerics.Vector3 o, float v) => o.X = v)", code);
      Assert.Contains("StructProperty<global::System.Numerics.Plane, global::System.Numerics.Vector3>(\"Normal\"", code);
      Assert.Contains("PublicFields | global::System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicConstructors | global::System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.NonPublicConstructors, typeof(global::System.Numerics.Quaternion))", code);
      Assert.Contains("return default(global::System.Numerics.Vector3).Equals(v);", code, "the default check by its typed Equals, as StructDefault");
      Assert.DoesNotContain("\"IsIdentity\"", code, "its properties are computed from the fields");
      Assert.Contains("Boxed<(int, string)>()", code, "tuples stay the runtime's");
    }

    [TestMethod]
    public void ParseFields()
    {
      Assert.AreEqual(0, MemberRules.ParseFields(" none ", 1));
      Assert.AreEqual(1, MemberRules.ParseFields("Attributed", 0));
      Assert.AreEqual(2, MemberRules.ParseFields("PUBLIC", 1));
      Assert.AreEqual(3, MemberRules.ParseFields("all", 1));
      Assert.AreEqual(1, MemberRules.ParseFields("nonsense", 1));
    }

    [TestMethod]
    public void Creator_OnlyWithAnAccessibleParameterlessConstructor()
    {
      GeneratorHarness.Result result = GeneratorHarness.Run(@"
using LsMsgPack;
namespace M
{
  public class WithArguments { public WithArguments(int a) { } public int A { get; set; } }
  public class PrivateConstructor { private PrivateConstructor() { } public int A { get; set; } }
  public class Required { public required int A { get; set; } }
  public abstract class Abstract { public int A { get; set; } }
  public class Plain { public int A { get; set; } }
  public class Root
  {
    public WithArguments W { get; set; }
    public PrivateConstructor P { get; set; }
    public Required R { get; set; }
    public Abstract X { get; set; }
    public Plain Y { get; set; }
  }

  [LsMsgPackSerializable(typeof(Root))]
  public partial class Context : LsMsgPackContext { }
}");
      result.AssertCompiles();
      string code = result.AllGenerated;
      Assert.Contains("Object<global::M.WithArguments>(null, new LsMsgPackCode", code);
      Assert.Contains("Object<global::M.PrivateConstructor>(null, new LsMsgPackCode", code);
      Assert.Contains("Object<global::M.Required>(null, new LsMsgPackCode", code);
      Assert.Contains("Object<global::M.Abstract>(null, null,", code, "no writer and reader for an abstract class (no instances of exactly its type)");
      Assert.Contains("Object<global::M.Plain>(() => new global::M.Plain(), new LsMsgPackCode", code);
    }

    [TestMethod]
    public void Inheritance_Generics_Collections_Structs()
    {
      GeneratorHarness.Result result = GeneratorHarness.Run(@"
using System.Collections.Generic;
using LsMsgPack;
namespace M
{
  public class Base { public int Id { get; set; } public virtual string Name { get; set; } }
  public class Derived : Base { public string Extra { get; set; } public override string Name { get; set; } }
  public class Wrapper<T> { public T Value { get; set; } }
  public struct Point { public int X { get; set; } public Base Owner { get; set; } }
  public interface IShape { int Corners { get; } }
  public class Outer { public class Inner { public int A { get; set; } } }
  public class Root
  {
    public Derived D { get; set; }
    public Wrapper<int> W { get; set; }
    public Dictionary<string, Outer.Inner> Map { get; set; }
    public HashSet<long> Set { get; set; }
    public Point[] Points { get; set; }
    public Point? Maybe { get; set; }
    public IShape Shape { get; set; }
    public IList<int> Numbers { get; set; }
    public int[,] Grid { get; set; }
    public byte[] Bytes { get; set; }
    public KeyValuePair<string, int> Pair { get; set; }
    public object Anything { get; set; }
  }

  [LsMsgPackSerializable(typeof(Root))]
  public partial class Context : LsMsgPackContext { }
}");
      result.AssertCompiles();
      string code = result.AllGenerated;
      Assert.Contains("Object<global::M.Base>(() => new global::M.Base(), new LsMsgPackCode", code);
      Assert.Contains("Property<global::M.Derived, string>(\"Name\"", code, "an override belongs to the derived class (its declaring type at runtime)");
      Assert.Contains("Property<global::M.Base, string>(\"Name\"", code);
      Assert.Contains("Object<global::M.Wrapper<int>>(() => new global::M.Wrapper<int>(), new LsMsgPackCode", code);
      Assert.Contains("Property<global::M.Wrapper<int>, int>(\"Value\"", code);
      Assert.Contains("Dictionary<string, global::M.Outer.Inner>()", code);
      Assert.Contains("Object<global::M.Outer.Inner>(", code);
      Assert.Contains("HashSet<long>()", code);
      Assert.Contains("Array<global::M.Point>()", code);
      Assert.Contains("Struct<global::M.Point>(null, new LsMsgPackCode", code);
      Assert.Contains("StructProperty<global::M.Point, int>(\"X\", (ref global::M.Point o) => o.X, (ref global::M.Point o, int v) => o.X = v)", code);
      Assert.Contains("GeneratedStructCode<global::M.Point>", code);
      Assert.Contains("Nullable<global::M.Point>()", code);
      Assert.Contains("Object<global::M.IShape>(null, null)", code);
      Assert.Contains("CollectionInterface<global::System.Collections.Generic.IList<int>>()", code);
      Assert.Contains("Boxed<int[,]>()", code);
      Assert.Contains("Boxed<global::System.Collections.Generic.KeyValuePair<string, int>>()", code);
      Assert.Contains("Boxed<object>()", code);
      Assert.DoesNotContain("<byte[]>", code.Replace("p.Value<byte[]>", ""), "bin is not generic (its value goes to the runtime's handler)");
      Assert.Contains("p.Runtime(t, c, ref o, key, infos[t])", code, "the runtime writes Owner, by reference");
    }

    #endregion

    #region Diagnostics

    private static void AssertDiagnostic(string source, string id)
    {
      GeneratorHarness.Result result = GeneratorHarness.Run(source);
      Assert.IsTrue(result.GeneratorDiagnostics.Any(d => d.Id == id), id + " expected, got: " + string.Join("\n", result.GeneratorDiagnostics));
      Assert.IsEmpty(result.Generated, "nothing is written for a context with errors");
    }

    [TestMethod]
    public void Diagnostic_NotPartial()
    {
      AssertDiagnostic(@"using LsMsgPack; public class A { public int X { get; set; } } [LsMsgPackSerializable(typeof(A))] public abstract class C : LsMsgPackContext { protected C() : base(1) { } }", "LSMP101");
    }

    [TestMethod]
    public void Diagnostic_NotAContext()
    {
      AssertDiagnostic(@"using LsMsgPack; public class A { public int X { get; set; } } [LsMsgPackSerializable(typeof(A))] public partial class C { }", "LSMP102");
    }

    [TestMethod]
    public void Diagnostic_Abstract()
    {
      AssertDiagnostic(@"using LsMsgPack; public class A { public int X { get; set; } } [LsMsgPackSerializable(typeof(A))] public abstract partial class C : LsMsgPackContext { }", "LSMP105");
    }

    [TestMethod]
    public void Diagnostic_DeclaresConstructor()
    {
      AssertDiagnostic(@"using LsMsgPack; public class A { public int X { get; set; } } [LsMsgPackSerializable(typeof(A))] public partial class C : LsMsgPackContext { public C() : base(1) { } }", "LSMP107");
    }

    [TestMethod]
    public void Diagnostic_OpenGeneric()
    {
      GeneratorHarness.Result result = GeneratorHarness.Run(@"using LsMsgPack; public class W<T> { public T X { get; set; } } [LsMsgPackSerializable(typeof(W<>))] public partial class C : LsMsgPackContext { }");
      Assert.IsTrue(result.GeneratorDiagnostics.Any(d => d.Id == "LSMP108"));
      result.AssertCompiles(); // the context is written, without the open type
    }

    #endregion

    #region Types only known at runtime (LSMP110)

    private const string Polymorphic = @"
using System.Collections.Generic;
using LsMsgPack;
namespace M
{
  public interface IShape { string Label { get; set; } }
  public abstract class Animal { public string Name { get; set; } }
  public class Circle : IShape { public string Label { get; set; } public double Radius { get; set; } }
  public class Dog : Animal { public bool Barks { get; set; } }
  public class Drawing
  {
    public IShape Main { get; set; }
    public List<IShape> Shapes { get; set; }
    public Dictionary<string, Animal> Pets { get; set; }
    public object Tag { get; set; }
    public string Title { get; set; }
  }

  [LsMsgPackSerializable(typeof(Drawing))]
  ROOTS
  public partial class Context : LsMsgPackContext { }
}";

    private static string[] Uncovered(GeneratorHarness.Result result)
    {
      return result.GeneratorDiagnostics.Where(d => d.Id == "LSMP110").Select(d => d.GetMessage()).OrderBy(m => m, StringComparer.Ordinal).ToArray();
    }

    [TestMethod]
    public void Uncovered_ReportedWhenPublishedAheadOfTime()
    {
      GeneratorHarness.Result result = GeneratorHarness.Run(Polymorphic.Replace("ROOTS", ""), msbuild: new Dictionary<string, string>() { { "PublishAot", "true" } });
      result.AssertCompiles();
      string[] messages = Uncovered(result);
      Assert.HasCount(4, messages, messages.Length + ": " + string.Join(" | ", messages));
      Assert.IsTrue(messages.Any(m => m.Contains("'M.Drawing.Main' holds values of 'M.IShape'")));
      Assert.IsTrue(messages.Any(m => m.Contains("'M.Drawing.Shapes' holds values of 'M.IShape'")), "the elements of a list");
      Assert.IsTrue(messages.Any(m => m.Contains("'M.Drawing.Pets' holds values of 'M.Animal'")), "the values of a dictionary");
      Assert.IsTrue(messages.Any(m => m.Contains("'M.Drawing.Tag' holds values of 'object'")));
      Assert.AreEqual("Model.cs", result.GeneratorDiagnostics.First(d => d.Id == "LSMP110").Location.GetLineSpan().Path, "at the property");
    }

    [TestMethod]
    public void Uncovered_NotReportedWithoutTrimmingOrAot()
    {
      GeneratorHarness.Result result = GeneratorHarness.Run(Polymorphic.Replace("ROOTS", ""));
      Assert.IsEmpty(Uncovered(result));
      foreach (string property in new[] { "PublishTrimmed", "IsAotCompatible", "IsTrimmable" })
        Assert.HasCount(4, Uncovered(GeneratorHarness.Run(Polymorphic.Replace("ROOTS", ""), msbuild: new Dictionary<string, string>() { { property, "true" } })), property);
    }

    [TestMethod]
    public void Uncovered_NotReportedForListedClasses()
    {
      GeneratorHarness.Result result = GeneratorHarness.Run(Polymorphic.Replace("ROOTS", "[LsMsgPackSerializable(typeof(Circle))] [LsMsgPackSerializable(typeof(Dog))]"),
        msbuild: new Dictionary<string, string>() { { "PublishAot", "true" } });
      result.AssertCompiles();
      string[] messages = Uncovered(result);
      Assert.HasCount(1, messages, "Circle implements IShape, Dog derives from Animal");
      Assert.Contains("'M.Drawing.Tag' holds values of 'object'", messages[0], "what an object holds cannot be told from the context");
    }

    #endregion

    #region The context of the assembly (compile-time options)

    private const string Markers = @"
using System;
using System.Runtime.Serialization;
using System.Text.Json.Serialization;
namespace M
{
  [Serializable] public class SerializableOne { public int A { get; set; } }
  [DataContract] public class ContractOne { [DataMember] public int A { get; set; } }
  public class JsonOne { public int A { get; set; } }
  [JsonSerializable(typeof(JsonOne))] public partial class JsonContext { }
  public class Unmarked { public int A { get; set; } }
  [Serializable] public class MyException : Exception { public int Code { get; set; } }
}";

    [TestMethod]
    public void MsBuildProperty_Serializable()
    {
      GeneratorHarness.Result result = GeneratorHarness.Run(Markers, msbuild: new Dictionary<string, string>() { { "LsMsgPackGenerate", "Serializable" }, { "RootNamespace", "Root.Space" } });
      result.AssertCompiles();
      string code = result.AllGenerated;
      Assert.Contains("namespace Root.Space", code);
      Assert.Contains("internal sealed partial class GeneratedMsgPackContext : global::LsMsgPack.LsMsgPackContext", code);
      Assert.Contains("Object<global::M.SerializableOne>", code);
      Assert.DoesNotContain("ContractOne", code);
      Assert.DoesNotContain("JsonOne", code);
      Assert.DoesNotContain("Unmarked", code);
      Assert.DoesNotContain("MyException", code, "exceptions are serializable for the binary formatter, not data");
    }

    [TestMethod]
    public void MsBuildProperty_DataContractAndJson()
    {
      GeneratorHarness.Result result = GeneratorHarness.Run(Markers, msbuild: new Dictionary<string, string>() { { "LsMsgPackGenerate", "DataContract;JsonSerializable" } });
      result.AssertCompiles();
      string code = result.AllGenerated;
      Assert.Contains("Object<global::M.ContractOne>", code);
      Assert.Contains("Object<global::M.JsonOne>", code);
      Assert.DoesNotContain("SerializableOne", code);
      Assert.Contains("namespace TestModels", code, "the assembly name without a root namespace");
    }

    [TestMethod]
    public void AssemblyAttribute_WinsOverMsBuild()
    {
      GeneratorHarness.Result result = GeneratorHarness.Run(Markers.Replace("namespace M", "[assembly: LsMsgPack.LsMsgPackGenerate(Include = LsMsgPack.LsMsgPackInclude.AllTypes, ContextName = \"Other.Name.AllContext\", AutoRegister = false)]\nnamespace M"),
        msbuild: new Dictionary<string, string>() { { "LsMsgPackGenerate", "Serializable" } });
      result.AssertCompiles();
      string code = result.AllGenerated;
      Assert.Contains("namespace Other.Name", code);
      Assert.Contains("partial class AllContext", code);
      foreach (string name in new[] { "SerializableOne", "ContractOne", "JsonOne", "Unmarked" })
        Assert.Contains("Object<global::M." + name + ">", code);
      Assert.DoesNotContain("MyException", code);
      Assert.IsFalse(result.Generated.ContainsKey("LsMsgPack.Registration.g.cs"), "AutoRegister = false");
    }

    [TestMethod]
    public void AssemblyContext_NameConflict()
    {
      GeneratorHarness.Result result = GeneratorHarness.Run(Markers + "namespace TestModels { public class GeneratedMsgPackContext { } }", msbuild: new Dictionary<string, string>() { { "LsMsgPackGenerate", "AllTypes" } });
      Assert.IsTrue(result.GeneratorDiagnostics.Any(d => d.Id == "LSMP106"));
      Assert.IsEmpty(result.Generated);
    }

    [TestMethod]
    public void NothingIsWrittenWithoutATrigger()
    {
      GeneratorHarness.Result result = GeneratorHarness.Run(Markers);
      Assert.IsEmpty(result.Generated);
    }

    [TestMethod]
    public void ParseInclude()
    {
      Assert.AreEqual(1 | 2 | 4 | 8, LsMsgPackGenerator.ParseInclude("AllTypes; serializable,DataContract | Json"));
      Assert.AreEqual(1, LsMsgPackGenerator.ParseInclude("true"));
      Assert.AreEqual(0, LsMsgPackGenerator.ParseInclude("nonsense"));
      Assert.AreEqual((int)(LsMsgPackInclude.AllTypes | LsMsgPackInclude.Serializable | LsMsgPackInclude.DataContract | LsMsgPackInclude.JsonSerializable), LsMsgPackGenerator.ParseInclude("AllTypes;Serializable;DataContract;JsonSerializable"));
    }

    #endregion
  }
}
