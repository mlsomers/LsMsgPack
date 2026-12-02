// What the explorers do when they open data: InspectorDocument.Load (unpack with PreservePackages, the tree model, validation, the objects),
// built against the working tree (explorer-new) and a git ref (explorer-base) by explorer/setup.sh. The data files are written once by
// explorer-new (`data`), both read the same files.
//
// Modes (the data directory first):
//   data <dir> <repo>                    writes the data files that are missing (deterministic)
//   phases <dir> [seconds=2] [prefix]    medians per phase: unpack, schema items, assessment, reconstruction, both validations, Load with 1000 and with no limit, search
//   alloc <dir> [prefix]                 per phase: time of one run, MB allocated, MB that stay alive (what the GC copies: the item tree, the objects)
//   types <dir> <file>                   allocated bytes by type per phase (sampled AllocationTick events)
//   load <dir> <file> <limit> <seconds>  Load in a loop (for perf), then one Load: allocated MB, GC pause, collections
//   stall <dir> <file> <limit> <seconds> Load on the thread pool as the Avalonia explorer does, while a thread ticks every 1 ms: its longest gaps are what a UI thread would feel
//   dump <dir> <out dir>                 the LoadResult (JSON), searches and assessments of a corpus in several settings, one file each (compare.sh diffs base and new)
using LsMsgPack;
using LsMsgPackDebug;
using LsMsgPackInspector;
using ObjectDebugger;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Tracing;
using System.IO;
using System.Linq;
using System.Text.Json;

public enum InvoiceStatus { Draft, Sent, Paid, Overdue, Cancelled }
public enum UnitOfMeasure { Piece, Hour, Kilogram, Meter, Liter, Box }
public class Address { public string Street { get; set; } public string HouseNumber { get; set; } public string PostalCode { get; set; } public string City { get; set; } public string Region { get; set; } public string CountryCode { get; set; } }
public class Customer { public int CustomerId { get; set; } public string CompanyName { get; set; } public string ContactName { get; set; } public string Email { get; set; } public string Phone { get; set; } public string VatNumber { get; set; } public Address BillingAddress { get; set; } public Address ShippingAddress { get; set; } }
public class InvoiceLine { public int LineNumber { get; set; } public string ProductCode { get; set; } public string Description { get; set; } public decimal Quantity { get; set; } public UnitOfMeasure Unit { get; set; } public decimal UnitPrice { get; set; } public decimal DiscountPercentage { get; set; } public decimal VatPercentage { get; set; } public decimal LineTotal { get; set; } }
public class Invoice { public Guid Id { get; set; } public string InvoiceNumber { get; set; } public DateTime InvoiceDate { get; set; } public DateTime DueDate { get; set; } public DateTime? PaidDate { get; set; } public InvoiceStatus Status { get; set; } public string Currency { get; set; } public string Reference { get; set; } public string Notes { get; set; } public Customer Customer { get; set; } public List<InvoiceLine> Lines { get; set; } public decimal SubTotal { get; set; } public decimal VatTotal { get; set; } public decimal Total { get; set; } }
public class Person { public string Name { get; set; } public Person Friend { get; set; } public List<Person> Others { get; set; } public object Anything { get; set; } }
public class Holder { public Dictionary<string, object> Bag { get; set; } public object[] Mixed { get; set; } public DateTimeOffset When { get; set; } public decimal Amount { get; set; } }

public static class Program
{
  /// <summary>
  /// inv-indexed: 2000 invoices with the defaults (array layout, indexed schema), inv-names: the same as maps with property names,
  /// maps20k: 20000 small dictionaries, inv-big: 20000 invoices (34 MB), allsmall: AllSmallTypes.MsgPack of the repository.
  /// </summary>
  private static readonly string[] Names = { "inv-indexed", "inv-names", "maps20k", "inv-big", "allsmall" };

  public static int Main(string[] args)
  {
    string mode = args[0];
    string dir = args[1];
    if (mode == "data")
    {
      WriteData(dir, args[2]);
      return 0;
    }
    Dictionary<string, byte[]> files = new Dictionary<string, byte[]>();
    foreach (string name in Names)
      if (File.Exists(Path.Combine(dir, name + ".msgpack")))
        files[name] = File.ReadAllBytes(Path.Combine(dir, name + ".msgpack"));

    switch (mode)
    {
      case "phases": Phases(files, Seconds(args, 2, 2), args.Length > 3 ? args[3] : null); break;
      case "alloc": Alloc(files, args.Length > 2 ? args[2] : null); break;
      case "types": Types(files[args[2]]); break;
      case "load": LoadLoop(files[args[2]], long.Parse(args[3]), Seconds(args, 4, 8)); break;
      case "stall": Stall(files[args[2]], long.Parse(args[3]), Seconds(args, 4, 15)); break;
      case "dump": Dump(files, args[2]); break;
      default: Console.Error.WriteLine("Unknown mode " + mode); return 1;
    }
    return 0;
  }

  private static double Seconds(string[] args, int index, double otherwise)
  {
    return args.Length > index ? double.Parse(args[index], System.Globalization.CultureInfo.InvariantCulture) : otherwise;
  }

  #region Data

  private static readonly string[] Companies = { "Acme Corporation", "Globex B.V.", "Initech Ltd.", "Umbrella GmbH" };
  private static readonly string[] Cities = { "Amsterdam", "Rotterdam", "London", "Berlin", "Paris", "Rome", "Madrid", "Utrecht" };
  private static readonly string[] Products = { "Consultancy services", "Software license (annual)", "Office chair, ergonomic", "USB-C docking station" };

  private static List<Invoice> CreateInvoices(int count)
  {
    Random rnd = new Random(42);
    List<Invoice> result = new List<Invoice>(count);
    for (int i = 0; i < count; i++)
    {
      Address a = new Address() { Street = "Main Street", HouseNumber = rnd.Next(1, 500).ToString(), PostalCode = rnd.Next(1000, 9999) + " AB", City = Cities[rnd.Next(8)], Region = i % 3 == 0 ? null : "Region", CountryCode = "NL" };
      DateTime d = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddDays(rnd.Next(365));
      Invoice inv = new Invoice()
      {
        Id = new Guid(rnd.Next(), 1, 2, 3, 4, 5, 6, 7, 8, 9, 10), InvoiceNumber = "INV-" + i.ToString("D5"), InvoiceDate = d, DueDate = d.AddDays(30), PaidDate = i % 2 == 0 ? d.AddDays(3) : (DateTime?)null,
        Status = (InvoiceStatus)rnd.Next(5), Currency = "EUR", Reference = "PO-" + rnd.Next(100000, 999999), Notes = i % 2 == 0 ? "Please mention the invoice number." : null,
        Customer = new Customer() { CustomerId = 10000 + i, CompanyName = Companies[rnd.Next(4)], ContactName = "Jan", Email = "x@y.example.com", Phone = "+31 10 1234567", VatNumber = "NL123B01", BillingAddress = a, ShippingAddress = a },
        Lines = new List<InvoiceLine>()
      };
      int n = rnd.Next(3, 25);
      for (int l = 1; l <= n; l++)
        inv.Lines.Add(new InvoiceLine() { LineNumber = l, ProductCode = "P" + rnd.Next(1000, 9999), Description = Products[rnd.Next(4)], Quantity = rnd.Next(1, 100), Unit = (UnitOfMeasure)rnd.Next(6), UnitPrice = Math.Round((decimal)(rnd.NextDouble() * 500), 2), DiscountPercentage = l % 4 == 0 ? 10m : 0m, VatPercentage = 21m, LineTotal = rnd.Next(1, 1000) });
      result.Add(inv);
    }
    return result;
  }

  private static void WriteData(string dir, string repo)
  {
    Directory.CreateDirectory(dir);
    Dictionary<string, Func<byte[]>> makers = new Dictionary<string, Func<byte[]>>()
    {
      { "inv-indexed", () => MsgPackSerializer.Serialize(CreateInvoices(2000), new MsgPackSettings()) },
      { "inv-names", () => MsgPackSerializer.Serialize(CreateInvoices(2000), new MsgPackSettings() { UseIndexedSchema = false, ObjectLayout = ObjectLayout.Map }) },
      { "maps20k", () =>
        {
          List<Dictionary<string, object>> maps = new List<Dictionary<string, object>>();
          for (int i = 0; i < 20000; i++)
            maps.Add(new Dictionary<string, object>() { { "id", i }, { "name", "item " + i }, { "price", i * 1.5 }, { "ok", i % 2 == 0 } });
          return MsgPackSerializer.Serialize(maps, new MsgPackSettings() { UseIndexedSchema = false });
        } },
      { "inv-big", () => MsgPackSerializer.Serialize(CreateInvoices(20000), new MsgPackSettings()) },
      { "allsmall", () => File.ReadAllBytes(Path.Combine(repo, "LsMsgPackVisualStudioPlugin", "PluginTester", "AllSmallTypes.MsgPack")) }
    };
    foreach (KeyValuePair<string, Func<byte[]>> maker in makers)
    {
      string path = Path.Combine(dir, maker.Key + ".msgpack");
      if (!File.Exists(path))
        File.WriteAllBytes(path, maker.Value());
      Console.WriteLine($"{maker.Key,-12} {new FileInfo(path).Length / 1024,8} KB");
    }
  }

  private static MsgPackSettings ItemSettings()
  {
    // As InspectorDocument reads (with the LsMsgPack extensions on)
    return new MsgPackSettings()
    {
      DynamicallyCompact = false, PreservePackages = true, CustomExtensionTypes = MsgPackSettings.Default_CustomExtensionTypes,
      ReadLsMsgPackExtensions = true, ReadStreams = true, ReadHubMessages = true, Compression = LsMsgPack.Compression.Lz4Compression.Block,
      TruncateValuesLargerThan = MsgPackSettings.PracticalDebuggingLimit
    };
  }

  private static MsgPackItem Unpack(byte[] data)
  {
    MpRoot root = MsgPackItem.UnpackMultiple(new MemoryStream(data, false), ItemSettings());
    return root.Count == 1 ? root[0] : root;
  }

  private static InspectorSettings Settings(long limit)
  {
    return new InspectorSettings() { DisplayLimit = limit, Objects = ObjectsMode.Show };
  }

  #endregion

  #region Timing

  private static double Median(List<double> values)
  {
    values.Sort();
    return values[values.Count / 2];
  }

  private static double Time(Action action, double seconds, int minRuns = 3)
  {
    action();
    action(); // past the first JIT tiers and the caches
    List<double> times = new List<double>();
    Stopwatch total = Stopwatch.StartNew();
    while ((times.Count < minRuns || total.Elapsed.TotalSeconds < seconds) && times.Count < 200)
    {
      Stopwatch sw = Stopwatch.StartNew();
      action();
      times.Add(sw.Elapsed.TotalMilliseconds);
    }
    return Median(times);
  }

  private static void Phases(Dictionary<string, byte[]> files, double seconds, string prefix)
  {
    Console.WriteLine($"{"file",-12} {"KB",7} {"unpack",8} {"schema",7} {"assess",7} {"recon",8} {"pvalid",7} {"ivalid",7} {"load1k",8} {"loadAll",8} {"search",7}   (ms, medians)");
    foreach (KeyValuePair<string, byte[]> f in files)
    {
      if (prefix != null ? !f.Key.StartsWith(prefix, StringComparison.Ordinal) : f.Key == "inv-big")
        continue; // inv-big only by name: its trees need more than 6 GB here
      byte[] data = f.Value;
      MsgPackItem item = null;
      double unpack = Time(() => item = Unpack(data), seconds);
      double schema = Time(() => RootObject.FindSchemaItems(item), seconds);
      double assess = Time(() => ObjectAssessment.Assess(item), seconds);
      RootObject root = null;
      double recon = Time(() => { root = new RootObject(); root.Reconstruct(item, null, data); }, seconds);
      double pvalid = Time(() => PayloadValidation.Validate(root), seconds);
      double ivalid = Time(() => ValidateAll(item), seconds);
      root = null;
      double load1k = Time(() => new InspectorDocument().Load(data, Settings(1000)), seconds);
      double loadAll = Time(() => new InspectorDocument().Load(data, Settings(0)), seconds, 2);
      InspectorDocument doc = new InspectorDocument();
      doc.Load(data, Settings(1000));
      double search = Time(() => doc.Search("Amsterdam", false), seconds);
      Console.WriteLine($"{f.Key,-12} {data.Length / 1024,7} {unpack,8:F1} {schema,7:F1} {assess,7:F1} {recon,8:F1} {pvalid,7:F1} {ivalid,7:F1} {load1k,8:F1} {loadAll,8:F1} {search,7:F1}");
    }
  }

  /// <summary>
  /// MsgPackValidation of every item (the inspector validates the displayed ones).
  /// </summary>
  private static int ValidateAll(MsgPackItem item)
  {
    int issues = 0;
    Stack<MsgPackItem> todo = new Stack<MsgPackItem>();
    todo.Push(item);
    while (todo.Count > 0)
    {
      MsgPackItem i = todo.Pop();
      if (i is null)
        continue;
      issues += MsgPackValidation.ValidateItem(i, long.MaxValue).Length;
      if (i is MpRoot r)
        for (int t = 0; t < r.Count; t++)
          todo.Push(r[t]);
      else if (i is MpArray a)
        foreach (MsgPackItem c in a.PackedValues)
          todo.Push(c);
      else if (i is MpMap m)
        foreach (KeyValuePair<MsgPackItem, MsgPackItem> kv in m.PackedValues)
        {
          todo.Push(kv.Key);
          todo.Push(kv.Value);
        }
    }
    return issues;
  }

  private static void Alloc(Dictionary<string, byte[]> files, string prefix)
  {
    foreach (KeyValuePair<string, byte[]> f in files)
    {
      if (prefix != null && !f.Key.StartsWith(prefix, StringComparison.Ordinal))
        continue;
      byte[] data = f.Value;
      for (int w = 0; w < 3; w++)
        new InspectorDocument().Load(data, Settings(1000));
      Console.WriteLine($"{f.Key}: {data.Length / 1048576.0:F1} MB");
      MsgPackItem item = null;
      RootObject root = null;
      object keep = null;
      Phase("unpack", () => item = Unpack(data));
      Phase("assess", () => keep = ObjectAssessment.Assess(item));
      Phase("reconstruct", () => { root = new RootObject(); root.Reconstruct(item, null, data); });
      Phase("payload valid.", () => keep = PayloadValidation.Validate(root));
      Phase("item valid.", () => keep = ValidateAll(item));
      Phase("search", () => keep = new ItemSearch("Amsterdam", false).FindAll(item, new List<MsgPackItem>()));
      GC.KeepAlive(item);
      GC.KeepAlive(root);
      item = null;
      root = null;
      keep = null;
      InspectorDocument doc = null;
      Phase("load 1000", () => { doc = new InspectorDocument(); doc.Load(data, Settings(1000)); }); // alive: the document keeps the item tree
      GC.KeepAlive(doc);
    }
  }

  private static void Phase(string name, Action action)
  {
    GC.Collect();
    GC.WaitForPendingFinalizers();
    GC.Collect();
    long live = GC.GetTotalMemory(true);
    long allocated = GC.GetAllocatedBytesForCurrentThread();
    Stopwatch sw = Stopwatch.StartNew();
    action();
    double ms = sw.Elapsed.TotalMilliseconds;
    allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
    long after = GC.GetTotalMemory(true);
    Console.WriteLine($"  {name,-15} {ms,7:F0} ms {allocated / 1048576.0,8:F1} MB allocated {(after - live) / 1048576.0,8:F1} MB alive after it");
  }

  private sealed class AllocListener : EventListener
  {
    private readonly Dictionary<string, long> _bytes = new Dictionary<string, long>();
    public bool On;

    protected override void OnEventSourceCreated(EventSource source)
    {
      if (source.Name == "Microsoft-Windows-DotNETRuntime")
        EnableEvents(source, EventLevel.Verbose, (EventKeywords)0x1); // GC: AllocationTick about every 100 KB
    }

    protected override void OnEventWritten(EventWrittenEventArgs e)
    {
      if (!On || !e.EventName.StartsWith("GCAllocationTick", StringComparison.Ordinal))
        return;
      string type = (string)e.Payload[e.PayloadNames.IndexOf("TypeName")];
      long amount = Convert.ToInt64(e.Payload[e.PayloadNames.IndexOf("AllocationAmount64")]);
      lock (_bytes)
      {
        _bytes.TryGetValue(type, out long sum);
        _bytes[type] = sum + amount;
      }
    }

    public void Print(int top)
    {
      long total = _bytes.Values.Sum();
      foreach (KeyValuePair<string, long> kv in _bytes.OrderByDescending(k => k.Value).Take(top))
        Console.WriteLine($"    {kv.Value * 100.0 / total,5:F1}%  {kv.Value / 3 / 1048576.0,7:F1} MB  {kv.Key}");
      _bytes.Clear();
    }
  }

  private static void Types(byte[] data)
  {
    using (AllocListener listener = new AllocListener())
    {
      for (int w = 0; w < 2; w++)
        new InspectorDocument().Load(data, Settings(1000));
      MsgPackItem item = Unpack(data);
      Action[] actions =
      {
        () => Unpack(data),
        () => ObjectAssessment.Assess(item),
        () => new RootObject().Reconstruct(item, null, data),
        () => ValidateAll(item),
        () => new InspectorDocument().Load(data, Settings(1000))
      };
      string[] names = { "unpack", "assess", "reconstruct", "item validation", "load 1000" };
      for (int i = 0; i < actions.Length; i++)
      {
        listener.On = true;
        for (int k = 0; k < 3; k++)
          actions[i]();
        listener.On = false;
        Console.WriteLine(names[i] + " (MB per run):");
        listener.Print(14);
      }
    }
  }

  private static void LoadLoop(byte[] data, long limit, double seconds)
  {
    InspectorSettings settings = Settings(limit);
    Stopwatch sw = Stopwatch.StartNew();
    int n = 0;
    while (sw.Elapsed.TotalSeconds < seconds)
    {
      new InspectorDocument().Load(data, settings);
      n++;
    }
    Console.WriteLine($"{n} loads, {sw.Elapsed.TotalMilliseconds / n:F1} ms each");
    long allocated = GC.GetTotalAllocatedBytes(true);
    TimeSpan pause = GC.GetTotalPauseDuration();
    int g0 = GC.CollectionCount(0), g1 = GC.CollectionCount(1), g2 = GC.CollectionCount(2);
    Stopwatch one = Stopwatch.StartNew();
    new InspectorDocument().Load(data, settings);
    Console.WriteLine($"one load {one.Elapsed.TotalMilliseconds:F0} ms, {(GC.GetTotalAllocatedBytes(true) - allocated) / 1048576.0:F0} MB allocated, GC pause {(GC.GetTotalPauseDuration() - pause).TotalMilliseconds:F0} ms, gen0/1/2 {GC.CollectionCount(0) - g0}/{GC.CollectionCount(1) - g1}/{GC.CollectionCount(2) - g2}");
  }

  private static void Stall(byte[] data, long limit, double seconds)
  {
    double worst = 0;
    List<double> gaps = new List<double>();
    bool done = false;
    System.Threading.Thread ticker = new System.Threading.Thread(() =>
    {
      Stopwatch t = Stopwatch.StartNew();
      double last = 0;
      while (!System.Threading.Volatile.Read(ref done))
      {
        System.Threading.Thread.Sleep(1);
        double now = t.Elapsed.TotalMilliseconds;
        if (now - last > 20)
          gaps.Add(now - last);
        worst = Math.Max(worst, now - last);
        last = now;
      }
    });
    ticker.Start();
    Stopwatch sw = Stopwatch.StartNew();
    int n = 0;
    InspectorDocument doc = new InspectorDocument(); // one document, as the explorer keeps: the previous tree is garbage while the next one loads
    while (sw.Elapsed.TotalSeconds < seconds)
    {
      System.Threading.Tasks.Task.Run(() => doc.Load(data, Settings(limit))).Wait();
      n++;
    }
    done = true;
    ticker.Join();
    gaps.Sort();
    Console.WriteLine($"{n} loads, {sw.Elapsed.TotalMilliseconds / n:F0} ms each; ticker: worst gap {worst:F0} ms, gaps over 20 ms per load {gaps.Count / (double)n:F1}, 90th percentile of those {(gaps.Count > 0 ? gaps[gaps.Count * 9 / 10] : 0):F0} ms");
  }

  #endregion

  #region Equivalence

  private static IEnumerable<KeyValuePair<string, byte[]>> Corpus(Dictionary<string, byte[]> files)
  {
    foreach (KeyValuePair<string, byte[]> f in files)
      if (f.Key != "inv-big")
        yield return f;

    Person a = new Person() { Name = "a" };
    Person b = new Person() { Name = "b", Friend = a };
    a.Friend = b;
    a.Others = new List<Person>() { a, b, new Person() { Name = "c", Friend = a, Anything = 42 } };
    a.Anything = "text";
    foreach (bool indexed in new[] { true, false })
      foreach (ObjectLayout layout in new[] { ObjectLayout.Array, ObjectLayout.Map })
        yield return new KeyValuePair<string, byte[]>($"refs-{indexed}-{layout}", MsgPackSerializer.Serialize(a, new MsgPackSettings() { ReferenceHandling = ReferenceHandling.Preserve, UseIndexedSchema = indexed, ObjectLayout = layout }));

    Holder h = new Holder()
    {
      Bag = new Dictionary<string, object>() { { "x", 1 }, { "y", "two" }, { "z", 3.5 }, { "w", null }, { "nested", new Person() { Name = "n" } } },
      Mixed = new object[] { 1, "s", 2.5m, DateTime.UnixEpoch, new byte[] { 1, 2 }, Guid.Empty, true, null },
      When = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.FromHours(2)),
      Amount = 1.25m
    };
    foreach (AddTypeIdOption option in new[] { AddTypeIdOption.IfAmbiguous, AddTypeIdOption.Always })
      foreach (bool indexed in new[] { true, false })
        yield return new KeyValuePair<string, byte[]>($"holder-{option}-{indexed}", MsgPackSerializer.Serialize(h, new MsgPackSettings() { AddTypeIdOptions = option, UseIndexedSchema = indexed, ObjectLayout = ObjectLayout.Map }));
    yield return new KeyValuePair<string, byte[]>("holder-described", MsgPackSerializer.Serialize(h, new MsgPackSettings() { SchemaVersion = SchemaVersion.Described }));

    byte[] names = files["inv-names"];
    yield return new KeyValuePair<string, byte[]>("cut-names", names.Take(names.Length / 3).ToArray());
    byte[] indexedInvoices = files["inv-indexed"];
    yield return new KeyValuePair<string, byte[]>("cut-indexed", indexedInvoices.Take(indexedInvoices.Length / 2 + 7).ToArray());
    byte[] corrupt = (byte[])files["maps20k"].Clone();
    for (int t = 1000; t < corrupt.Length; t += 997)
      corrupt[t] = 0xC1;
    yield return new KeyValuePair<string, byte[]>("corrupt-maps", corrupt);
    yield return new KeyValuePair<string, byte[]>("lz4", MsgPackSerializer.Serialize(new Person[] { a }, new MsgPackSettings() { Compression = LsMsgPack.Compression.Lz4Compression.Block, ReferenceHandling = ReferenceHandling.Preserve }));
    yield return new KeyValuePair<string, byte[]>("two-payloads", files["allsmall"].Concat(MsgPackSerializer.Serialize(h)).ToArray());
  }

  private static void Dump(Dictionary<string, byte[]> files, string outDir)
  {
    Directory.CreateDirectory(outDir);
    JsonSerializerOptions json = new JsonSerializerOptions() { WriteIndented = false };
    foreach (KeyValuePair<string, byte[]> f in Corpus(files))
      foreach (long limit in new long[] { 1000, 0, 7 })
        foreach (bool keepGoing in new[] { false, true })
        {
          InspectorDocument doc = new InspectorDocument();
          LoadResult result = doc.Load(f.Value, new InspectorSettings() { DisplayLimit = limit, ContinueOnError = keepGoing, Objects = ObjectsMode.Show });
          string path = Path.Combine(outDir, $"{f.Key}-{limit}-{keepGoing}.json");
          using (FileStream file = File.Create(path))
            JsonSerializer.Serialize(file, result, json); // to the file: a string of the unlimited results of the invoices does not fit in memory
          result = null;
          using (StreamWriter w = new StreamWriter(path, true))
          {
            w.WriteLine();
            foreach (string text in new[] { "a", "Amsterdam", "1", "2.5", "true", "INV-00007", "x" })
              w.WriteLine(text + ": " + JsonSerializer.Serialize(doc.Search(text, false)));
            // The assessment walks kept items, other trees as nodes: both
            foreach (bool preserve in new[] { true, false })
            {
              MpRoot root = MsgPackItem.UnpackMultiple(new MemoryStream(f.Value, false), new MsgPackSettings() { PreservePackages = preserve, ContinueProcessingOnBreakingError = keepGoing });
              ObjectAssessment assessment = ObjectAssessment.Assess(root.Count == 1 ? root[0] : root);
              w.WriteLine($"assessment, PreservePackages {preserve}: {assessment.Confidence} {assessment.Reason}");
            }
          }
        }
    Console.WriteLine($"{Directory.GetFiles(outDir).Length} files in {outDir}");
  }

  #endregion
}
