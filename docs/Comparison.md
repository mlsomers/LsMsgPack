# LsMsgPack vs MessagePack-CSharp vs Nerdbank.MessagePack

All three serialize .NET classes to MsgPack. This page compares their features, speed and size. It's written by LsMsgPack's author, and the benchmarks are in this repository ([how to run them](#how-it-was-measured)). Open an issue if one of the other libraries can be set up faster than it is here.

> **Benchmark your own use case.** These numbers come from two data models on one machine. MessagePack-CSharp and Nerdbank.MessagePack will probably always have scenarios where they excel, and some of those aren't measured here. Before you choose, run a benchmark with your own data, on your own target platform.

For LsMsgPack's other settings, the [configurator](http://infotopie.nl/LsMsgPack/configurator.html) combines these benchmarks with the measured cost of each option. The [savings calculator](http://infotopie.nl/LsMsgPack/cloud-savings.html) turns the sizes and write times of this page into traffic, money and CPU hours per month.

## When to pick which

**LsMsgPack** when you want:

- **Polymorphism without attributes.** A `List<Shape>`, or a property declared as an interface or `object`, round trips out of the box through type ids. The other two need `[Union]`, or `[DerivedTypeShape]` / `DerivedTypeUnion`. Add a [type guard](security.md) for data you don't trust.
- **A schema in the payload.** The default [indexed schema](schema.md) lists property names once per message, so data from older or newer versions of your classes loads by name. With the other two you choose between arrays (the `[Key]` order is the contract) and maps (every name in every object).
- **F# types without setup.** Options as their values, unions with their case names (as System.Text.Json writes them), lists and maps: see [FSharp.md](FSharp.md). MessagePack-CSharp needs its F# extension package and writes cases by number.
- **A TypeScript client** for your ASP.NET backend: [@lsmsgpack/client](TypeScriptClient.md) with generated [models](TypeScriptModels.md).
- **Plain classes on a JIT:** no attributes, `partial` classes or source generator. The [generator](SourceGenerator.md) is optional there: LsMsgPack compiles the same writers and readers at runtime, so it writes and reads about as fast without it (maps keyed by property names it reads faster without it).
- **[ReadDifferences](ReadDifferences.md)** to relieve your helpdesk: show the detailed differences, such as misspelled or missing fields, in a customer portal or in the logs.
- **[Streaming](Streaming.md)** of large datasets (such as daily stock or turnover reports), also to a file with indexes for random access seeking.
- **A SignalR hub protocol** ([LsMsgPack.SignalR](SignalR.md)): about twice as fast as Microsoft's MessagePack protocol, which is built on MessagePack-CSharp. Registered as "messagepack" it writes that protocol's bytes, so existing clients keep working.
- Also: [ADO.NET data readers](DataReader.md), and [presets](Compatibility.md#lsmsgpack-presets) for exchanging data with the other two.

**[MessagePack-CSharp](https://github.com/MessagePack-CSharp/MessagePack-CSharp)** when you want:

- **A long track record.** It's widely used in production, and ASP.NET Core SignalR's MessagePack protocol is built on it.
- **Unity on every platform, or typeless serialization.** LsMsgPack is tested with Unity 6 on desktop (Mono and IL2CPP), WebGL and Android, not yet on iOS or consoles.
- **The smallest library, except under NativeAOT, and the smallest payloads with decimal values as text** (see the tables below).
- **Fast writes of small messages as maps:** 1.2-1.4x as fast as LsMsgPack in the game benchmark, also against its generated code.

**[Nerdbank.MessagePack](https://github.com/AArnott/Nerdbank.MessagePack)** when you want:

- **NativeAOT and trimming as the main target**, with PolyType's shape model. It added the least to a NativeAOT app here, without trim or AOT warnings.
- **Async serialization** straight to and from pipes and streams.
- **Structural equality or JSON schemas** for your types.

**Not LsMsgPack (yet) when:**

- **You need a track record.** It has no known production users, and breaking changes are still allowed. Pin the version and check the release notes before upgrading.
- **You target NativeAOT, WebAssembly AOT or iOS and don't want a source generator.** Without it, LsMsgPack runs under NativeAOT by reflection only when the app keeps its model classes from the trimmer, and the app has to keep some collections itself (see [Without the generator](SourceGenerator.md#without-the-generator)).
- **The other side uses another library's polymorphism format.** LsMsgPack can't read or write their unions. See [what settings cannot match](Compatibility.md#what-settings-cannot-match).
- **You need Unity on iOS or consoles:** LsMsgPack is tested with Unity 6 in the editor, in Mono and IL2CPP players on Linux, in WebGL players and on Android, not on those platforms yet (see [Unity](Unity.md)).

**Whatever you pick,** LsMsgPack's debugging tools help you track down issues with any of these libraries: the standalone [MsgPack Explorer](../README.md#standalone-debugger-for-windows) for Windows, the [Fiddler inspector](../README.md#fiddler-integration), the [Visual Studio debugger visualizer](../README.md#visual-studio-integration), the [VS Code extension](../LsMsgPackVsCode/README.md) and the [MCP server](Mcp.md) for AI agents.

In the tables, each column runs from green (the best value, also in bold) to red (the worst); in the package size table each row does. System.Text.Json is the baseline and isn't colored.

## Package size

What each library adds to an app, with its dependencies. Generated code isn't counted (except where noted), because it depends on your model.

| Target | LsMsgPack | MessagePack-CSharp | Nerdbank.MessagePack |
|---|---|---|---|
| .NET 10 | $\color{#613500}\text{834.0 KB (2 dlls)}$ | $\color{#009600}\textbf{434.3 KB (3)}$ | $\color{#960000}\text{1,049.5 KB (3)}$ |
| .NET 8 | $\color{#564000}\text{834.0 KB (2)}$ | $\color{#009600}\textbf{433.8 KB (3)}$ | $\color{#960000}\text{1,130.6 KB (4)}$ |
| .NET Framework 4.8 | $\color{#078F00}\text{1,107.1 KB (6)}$ | $\color{#009600}\textbf{1,035.5 KB (10)}$ | $\color{#960000}\text{2,530.8 KB (15)}$ |
| NativeAOT, .NET 10, linux-x64: growth of the executable, including the generated code of one small class | $\color{#514500}\text{3.38 MB}$ | $\color{#960000}\text{4.20 MB}$ | $\color{#009600}\textbf{2.42 MB}$ |
| NuGet download, not deployed as a whole | $\color{#039300}\text{1,380.9 KB}$ | $\color{#009600}\textbf{1,342.8 KB}$ | $\color{#960000}\text{3,020.7 KB}$ |

- **Debug symbols:** on .NET 8 and later, LsMsgPack's dlls include 135.7 KB of embedded debug symbols and the other two libraries' none. Without those LsMsgPack would be about 698 KB.
- **.NET Framework:** much of the difference is framework packages such as `System.Text.Json` and `System.Collections.Immutable`, which your app may already deploy.
- **NativeAOT:** the executable only holds the code an app reaches, so a real app's numbers will differ. MessagePack-CSharp ran correctly but reported trim and AOT warnings at publish.
- **NuGet download:** the packages of the .NET 10 dependency tree, with all their target frameworks, analyzers and generators.

## Benchmark: invoices

100 invoices with strings, decimals, `DateTime`s, a `Guid`, enums, a nested customer and 3-24 lines each. The time is for 20 rounds of `Serialize` to a `byte[]` or `Deserialize` from one, with the speed relative to System.Text.Json.

| Setup | Size | Write | Read |
|---|---|---|---|
| System.Text.Json | 330.6 KB (100%) | 16.25 ms | 28.14 ms |
| **Arrays** |  |  |  |
| MessagePack-CSharp, `[Key(n)]`, generated | $\color{#009600}\textbf{107.4 KB (32\%)}$ | $\color{#811500}\text{11.11 ms (1.5x)}$ | $\color{#573F00}\text{16.77 ms (1.7x)}$ |
| MessagePack-CSharp, also native Guid and decimal | $\color{#356100}\text{200.6 KB (61\%)}$ | $\color{#4F4700}\text{7.76 ms (2.1x)}$ | $\color{#425400}\text{13.73 ms (2.0x)}$ |
| Nerdbank.MessagePack, `PerfOverSchemaStability`, generated shapes | $\color{#356100}\text{200.6 KB (61\%)}$ | $\color{#356100}\text{5.96 ms (2.7x)}$ | $\color{#4C4A00}\text{15.17 ms (1.9x)}$ |
| LsMsgPack, `MessagePackCSharp()` preset (MessagePack-CSharp's bytes) | $\color{#009600}\textbf{107.4 KB (32\%)}$ | $\color{#0F8700}\text{3.43 ms (4.7x)}$ | $\color{#0D8900}\text{6.08 ms (4.6x)}$ |
| LsMsgPack, no schema | $\color{#267000}\text{175.3 KB (53\%)}$ | $\color{#019500}\text{2.47 ms (6.6x)}$ | $\color{#009600}\textbf{4.23 ms (6.7x)}$ |
| the same, generated |  | $\color{#009600}\textbf{2.41 ms (6.7x)}$ | $\color{#019500}\text{4.44 ms (6.3x)}$ |
| LsMsgPack, default options (indexed schema) | $\color{#3D5900}\text{215.6 KB (65\%)}$ | $\color{#0B8B00}\text{3.18 ms (5.1x)}$ | $\color{#019500}\text{4.37 ms (6.4x)}$ |
| the same, generated |  | $\color{#069000}\text{2.84 ms (5.7x)}$ | $\color{#029400}\text{4.55 ms (6.2x)}$ |
| **Maps** |  |  |  |
| MessagePack-CSharp, `keyAsPropertyName`, generated | $\color{#613500}\text{278.9 KB (84\%)}$ | $\color{#960000}\text{12.54 ms (1.3x)}$ | $\color{#752100}\text{21.24 ms (1.3x)}$ |
| Nerdbank.MessagePack, defaults, generated shapes | $\color{#960000}\text{372.1 KB (113\%)}$ | $\color{#5B3B00}\text{8.55 ms (1.9x)}$ | $\color{#8B0B00}\text{24.33 ms (1.2x)}$ |
| LsMsgPack, `MessagePackCSharp()` preset (MessagePack-CSharp's bytes) | $\color{#613500}\text{278.9 KB (84\%)}$ | $\color{#326400}\text{5.80 ms (2.8x)}$ | $\color{#108600}\text{6.59 ms (4.3x)}$ |
| LsMsgPack, property names | $\color{#762000}\text{315.1 KB (95\%)}$ | $\color{#1F7700}\text{4.53 ms (3.6x)}$ | $\color{#039300}\text{4.73 ms (5.9x)}$ |
| the same, generated |  | $\color{#1D7900}\text{4.34 ms (3.7x)}$ | $\color{#049200}\text{4.83 ms (5.8x)}$ |
| LsMsgPack, indexed schema | $\color{#445200}\text{227.4 KB (69\%)}$ | $\color{#207600}\text{4.56 ms (3.6x)}$ | $\color{#069000}\text{5.15 ms (5.5x)}$ |
| **Without attributes or generated code (maps)** |  |  |  |
| MessagePack-CSharp, contractless | $\color{#613500}\text{278.9 KB (84\%)}$ | $\color{#880E00}\text{11.62 ms (1.4x)}$ | $\color{#771F00}\text{21.42 ms (1.3x)}$ |
| Nerdbank.MessagePack, reflection | $\color{#960000}\text{372.1 KB (113\%)}$ | $\color{#633300}\text{9.10 ms (1.8x)}$ | $\color{#960000}\text{25.95 ms (1.1x)}$ |

- **Size depends mostly on decimals and Guids.** MessagePack-CSharp's default writes them as text (`"123.45"` is 7 bytes, a binary decimal 18), which makes it the smallest here. LsMsgPack's own arrays are smaller than the native rows because it writes a zero decimal as nil. The indexed schema costs 12 percentage points on these arrays.
- **Writing:** LsMsgPack was the fastest in every layout, with or without generated code: on arrays 2.4x as fast as Nerdbank.MessagePack (2.47 ms against 5.96 ms, with a 13% smaller payload). LsMsgPack compiles its writers at runtime (after 1000 objects of a class, see [the source generator](SourceGenerator.md)), so generated code writes about as fast: 4% faster with property names, 2% on arrays without a schema. With the schema it wrote 11% faster in the medians, but an interleaved A/B of this build and the previous rerun's measured 2.6-3.2 ms with and without it: placement in memory (see [how it was measured](#how-it-was-measured)).
- **Reading:** LsMsgPack was the fastest, with or without generated code: 3.0-3.6x as fast as the other two on arrays with binary decimals, 4.4-4.5x as fast as MessagePack-CSharp on maps keyed by property names. LsMsgPack compiles its readers at runtime too (after 1000 objects of a class), the same code as the generated readers. Here the generated code read arrays 4-5% slower than LsMsgPack without it: all setups share one process and its JIT profile. Measured one setup per process, both read arrays equally fast.
- **Same bytes:** LsMsgPack's preset wrote MessagePack-CSharp's arrays 3.2x and its maps 2.2x as fast, and read them 2.8x and 3.2x as fast.
- **Allocations** were about the same for all MsgPack setups: roughly the payload when writing, the objects (4.5 KB per invoice) when reading.

## Benchmark: game messages

A 16 player game: each tick a client sends its state (14 numbers, with two `Vec3` struct properties) and receives a snapshot of the 15 other players. The times are per message, for `Serialize` to a new `byte[]` and `Deserialize` from one. Schema reference rows share the schemas once when connecting (`SchemaStore`), and write 18 bytes per message instead of the inline schema.

| Setup | Size: state / snapshot | State: write / read | Snapshot: write / read |
|---|---|---|---|
| System.Text.Json | 190 B / 2,928 B | 1,287 / 1,439 ns | 18.32 / 21.16 µs |
| **Arrays** |  |  |  |
| MessagePack-CSharp, `[Key(n)]`, generated | $\color{#0A8C00}\text{51 B}$ / $\color{#0B8B00}\text{775 B}$ | $\color{#118500}\text{115}$ / $\color{#158100}\text{189 ns}$ | $\color{#177F00}\text{1.41}$ / $\color{#118500}\text{2.41 µs}$ |
| Nerdbank.MessagePack, `PerfOverSchemaStability`, generated shapes | $\color{#0A8C00}\text{51 B}$ / $\color{#0B8B00}\text{775 B}$ | $\color{#267000}\text{139}$ / $\color{#227400}\text{231 ns}$ | $\color{#425400}\text{2.18}$ / $\color{#207600}\text{3.11 µs}$ |
| LsMsgPack, `MessagePackCSharp()` preset (MessagePack-CSharp's bytes) | $\color{#0A8C00}\text{51 B}$ / $\color{#0B8B00}\text{775 B}$ | $\color{#009600}\textbf{96}$ / $\color{#009600}\text{124 ns}$ | $\color{#009600}\textbf{1.01}$ / $\color{#009600}\text{1.60 µs}$ |
| LsMsgPack, no schema | $\color{#009600}\textbf{45 B}$ / $\color{#009600}\textbf{690 B}$ | $\color{#0A8C00}\text{108}$ / $\color{#009600}\textbf{123 ns}$ | $\color{#0B8B00}\text{1.21}$ / $\color{#009600}\textbf{1.59 µs}$ |
| the same, generated |  | $\color{#0B8B00}\text{109}$ / $\color{#039300}\text{133 ns}$ | $\color{#0B8B00}\text{1.20}$ / $\color{#039300}\text{1.73 µs}$ |
| LsMsgPack, schema reference | $\color{#1E7800}\text{63 B}$ / $\color{#029400}\text{708 B}$ | $\color{#197D00}\text{125}$ / $\color{#078F00}\text{144 ns}$ | $\color{#0E8800}\text{1.25}$ / $\color{#019500}\text{1.66 µs}$ |
| the same, generated |  | $\color{#1C7A00}\text{128}$ / $\color{#0B8B00}\text{157 ns}$ | $\color{#0E8800}\text{1.26}$ / $\color{#059100}\text{1.81 µs}$ |
| LsMsgPack, default options (indexed schema) | $\color{#8F0700}\text{131 B}$ / $\color{#118500}\text{826 B}$ | $\color{#3C5A00}\text{165}$ / $\color{#078F00}\text{144 ns}$ | $\color{#1B7B00}\text{1.48}$ / $\color{#019500}\text{1.66 µs}$ |
| the same, generated |  | $\color{#3A5C00}\text{162}$ / $\color{#0A8C00}\text{154 ns}$ | $\color{#1B7B00}\text{1.49}$ / $\color{#059100}\text{1.81 µs}$ |
| LsMsgPack, default options, `System.Numerics.Vector3` properties | $\color{#960000}\text{135 B}$ / $\color{#128400}\text{831 B}$ | $\color{#3E5800}\text{167}$ / $\color{#088E00}\text{147 ns}$ | $\color{#1D7900}\text{1.52}$ / $\color{#039300}\text{1.72 µs}$ |
| the same, generated |  | $\color{#3B5B00}\text{164}$ / $\color{#088E00}\text{149 ns}$ | $\color{#1B7B00}\text{1.49}$ / $\color{#039300}\text{1.75 µs}$ |
| LsMsgPack, default options, `[DataMember]` fields | $\color{#930300}\text{133 B}$ / $\color{#118500}\text{829 B}$ | $\color{#405600}\text{169}$ / $\color{#088E00}\text{149 ns}$ | $\color{#1F7700}\text{1.55}$ / $\color{#039300}\text{1.73 µs}$ |
| the same, generated |  | $\color{#3A5C00}\text{162}$ / $\color{#098D00}\text{153 ns}$ | $\color{#1B7B00}\text{1.48}$ / $\color{#059100}\text{1.82 µs}$ |
| **Maps** |  |  |  |
| MessagePack-CSharp, `keyAsPropertyName`, generated | $\color{#821400}\text{123 B}$ / $\color{#960000}\text{1,890 B}$ | $\color{#346200}\text{156}$ / $\color{#4D4900}\text{367 ns}$ | $\color{#306600}\text{1.85}$ / $\color{#4A4C00}\text{5.08 µs}$ |
| Nerdbank.MessagePack, defaults, generated shapes | $\color{#821400}\text{123 B}$ / $\color{#960000}\text{1,890 B}$ | $\color{#960000}\text{268}$ / $\color{#960000}\text{600 ns}$ | $\color{#960000}\text{3.66}$ / $\color{#960000}\text{8.65 µs}$ |
| LsMsgPack, property names | $\color{#6C2A00}\text{110 B}$ / $\color{#7F1700}\text{1,703 B}$ | $\color{#5F3700}\text{205}$ / $\color{#098D00}\text{152 ns}$ | $\color{#583E00}\text{2.56}$ / $\color{#098D00}\text{2.00 µs}$ |
| the same, generated |  | $\color{#4D4900}\text{184}$ / $\color{#0C8A00}\text{162 ns}$ | $\color{#4D4900}\text{2.37}$ / $\color{#0C8A00}\text{2.14 µs}$ |
| LsMsgPack, property names, `[DataMember]` fields | $\color{#6C2A00}\text{110 B}$ / $\color{#7F1700}\text{1,703 B}$ | $\color{#573F00}\text{196}$ / $\color{#0A8C00}\text{155 ns}$ | $\color{#554100}\text{2.51}$ / $\color{#0A8C00}\text{2.05 µs}$ |

- **Arrays:** LsMsgPack wrote the fastest, with or without generated code: its preset 96 ns per state and 1.01 µs per snapshot against MessagePack-CSharp's 115 ns and 1.41 µs. With the inline schema in every message (default options) LsMsgPack wrote states slower than MessagePack-CSharp (162-165 ns) and snapshots about as fast (1.48-1.49 µs). LsMsgPack read faster in every array setup, with or without generated code (123-157 ns per state against 189 ns).
- **Maps:** MessagePack-CSharp wrote the fastest, also against generated LsMsgPack (156 ns against 184 ns per state). LsMsgPack read 2.3-2.4x as fast (152 ns without and 162 ns with generated code, against 367 ns per state).
- **`Vector3` and fields:** with `System.Numerics.Vector3` (written by its public fields) or `[DataMember]` fields instead of properties, LsMsgPack wrote and read as fast as with the `Vec3` properties (within 5%). Their sizes differ only by the type names in the indexed schema. Keyed by property names, the fields are the same bytes as the properties.
- **Leave the inline schema out of small messages.** It writes the names in every message: 131 B per state against 45 B. Use arrays without a schema, or a schema reference to keep reading by name across versions.
- **Size:** LsMsgPack's arrays are the smallest because a zero is written as nil. As a side effect, `-0.0` reads back as `0.0`. The other two keep the sign.
- **Allocations:** writing to a reused buffer allocated 0 B in every MsgPack setup (an `ArrayBufferWriter<byte>`). Reading allocated the same in all of them (64 B per state, 1,168 B per snapshot). With `Vec3` as a class, LsMsgPack allocated more when reading (120 B and 2,008 B) and took up to 1.4x as long.
- **JSON** took 8-13x as long as MessagePack-CSharp, with payloads 3.7x as large.

## How it was measured

- **Versions:** MessagePack-CSharp 3.1.12, Nerdbank.MessagePack 1.4.104 (PolyType 1.4.1), and LsMsgPack built from this repository, December 2026.
- **Setups:** each library's fastest documented setup that the test covers (LsMsgPack's rows without generated code are measured after it compiled its writers and readers, see [the source generator](SourceGenerator.md)), with default (trusted data) security and no compression. The test checks every round trip, and that the `MessagePackCSharp()` preset writes MessagePack-CSharp's bytes.
- **Timing:** Intel i7-7700K, Linux, .NET 10.0.15, Release build. `Stopwatch` rather than BenchmarkDotNet, the fastest of 7 interleaved passes per run, and the tables have the medians of three runs. Between the runs most times varied by less than 10%. The third run read the invoices 6-14% slower in every LsMsgPack setup, the other libraries up to 9%. LsMsgPack's generated invoice writes of arrays without a schema took 2.41 ms in two runs and 2.77 ms in the third, and its preset's snapshot writes 1.23 µs in the first run against 1.00-1.01 µs in the other two, with the same build. An interleaved A/B of this build and the previous rerun's measured 2.8-3.2 ms for the generated invoice writes with the schema in both (2.84 ms in the table): placement in memory, which can move such times by 10-20%. All setups share one process and its JIT profile, so running each library alone can give different numbers (LsMsgPack's generated readers: see the invoices).
- **Not measured:** the other libraries under NativeAOT (LsMsgPack's NativeAOT speed: [SourceGenerator.md](SourceGenerator.md#measurements)), the `IBufferWriter<byte>` and `Stream` overloads for invoices (the other two libraries are built around `IBufferWriter<byte>`), large binary data, deep nesting, polymorphic lists, `UntrustedData` security, and reading from a slice of a larger buffer.
- **Package size:** a minimal console app per library with one small class that writes and reads it, published framework-dependent in Release. The sizes are the dlls of the published folder, without the app's own. The NativeAOT row subtracts the size of an app without a serializer. The apps ran on .NET 8, .NET 10 and NativeAOT; the .NET Framework row counts the published files only. KB and MB are 1,000 and 1,000,000 bytes.

To run the benchmarks:

```bash
dotnet test LsMsgPackInteropTests/LsMsgPackInteropTests.csproj -c Release --filter "FullyQualifiedName~BenchmarkLibraries|FullyQualifiedName~BenchmarkGame" --logger "console;verbosity=detailed"
```
