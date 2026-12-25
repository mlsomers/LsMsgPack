# LsMsgPack vs MessagePack-CSharp vs Nerdbank.MessagePack

All three serialize .NET classes to MsgPack. This page compares their features, speed and size. It's written by LsMsgPack's author, and the benchmarks are in this repository ([how to run them](#how-it-was-measured)). Open an issue if one of the other libraries can be set up faster than it is here.

> **Benchmark your own use case.** These numbers come from two data models on one machine. MessagePack-CSharp and Nerdbank.MessagePack will probably always have scenarios where they excel, and some of those aren't measured here. Before you choose, run a benchmark with your own data, on your own target platform.

For LsMsgPack's other settings, the [configurator](http://infotopie.nl/LsMsgPack/configurator.html) combines these benchmarks with the measured cost of each option. The [savings calculator](http://infotopie.nl/LsMsgPack/cloud-savings.html) turns the sizes and write times of this page into traffic, money and CPU hours per month.

## When to pick which

**LsMsgPack** when you want:

- **Polymorphism without attributes.** A `List<Shape>`, or a property declared as an interface or `object`, round trips out of the box through type ids. The other two need `[UnionTag]`, or `[DerivedTypeShape]` / `DerivedTypeUnion`. Add a [type guard](security.md) for data you don't trust.
- **A schema in the payload.** The default [indexed schema](schema.md) lists property names once per message, so data from older or newer versions of your classes loads by name. With the other two you choose between arrays (the `[Key]` order is the contract) and maps (every name in every object).
- **F# types without setup.** Options as their values, unions with their case names (as System.Text.Json writes them), lists and maps: see [FSharp.md](FSharp.md). MessagePack-CSharp needs its F# extension package and writes cases by number.
- **A TypeScript client** for your ASP.NET backend: [@lsmsgpack/client](TypeScriptClient.md) with generated [models](TypeScriptModels.md).
- **Plain classes on a JIT:** no attributes, `partial` classes or source generator. The [generator](SourceGenerator.md) is optional there: LsMsgPack compiles the same writers and readers at runtime, so it writes and reads about as fast without it, and small messages faster.
- **[ReadDifferences](ReadDifferences.md)** to relieve your helpdesk: show the detailed differences, such as misspelled or missing fields, in a customer portal or in the logs.
- **[Streaming](Streaming.md)** of large datasets (such as daily stock or turnover reports), also to a file with indexes for random access seeking.
- **A SignalR hub protocol** ([LsMsgPack.SignalR](SignalR.md)): about twice as fast as Microsoft's MessagePack protocol, which is built on MessagePack-CSharp. Registered as "messagepack" it writes that protocol's bytes, so existing clients keep working.
- Also: [ADO.NET data readers](DataReader.md), and [presets](Compatibility.md#lsmsgpack-presets) for exchanging data with the other two.

**[MessagePack-CSharp](https://github.com/MessagePack-CSharp/MessagePack-CSharp)** when you want:

- **A long track record.** It's widely used in production, and ASP.NET Core SignalR's MessagePack protocol is built on it.
- **Unity on every platform, or typeless serialization.** LsMsgPack is tested with Unity 6 on desktop (Mono and IL2CPP), WebGL and Android, not yet on iOS or consoles.
- **The smallest library on .NET 8 and later and under NativeAOT, and the smallest payloads with decimal values as text** (see the tables below).
- **Fast small messages:** it wrote the fastest in the game benchmark: 1.15x as fast as LsMsgPack with the same bytes (arrays), 1.3-1.4x as fast as maps (1.7x against LsMsgPack's generated code). It also read a small object of strings 1.3x as fast.

**[Nerdbank.MessagePack](https://github.com/AArnott/Nerdbank.MessagePack)** when you want:

- **NativeAOT and trimming as the main target**, with PolyType's shape model, without trim or AOT warnings.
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
| .NET 10 | $\color{#564000}\text{865.8 KB (2 dlls)}$ | $\color{#009600}\textbf{620.0 KB (2)}$ | $\color{#960000}\text{1,049.5 KB (3)}$ |
| .NET 8 | $\color{#3F5700}\text{865.8 KB (2)}$ | $\color{#009600}\textbf{671.9 KB (3)}$ | $\color{#960000}\text{1,130.6 KB (4)}$ |
| .NET Framework 4.8 | $\color{#009600}\textbf{1,137.8 KB (6)}$ | $\color{#613500}\text{2,040.7 KB (13)}$ | $\color{#960000}\text{2,530.8 KB (15)}$ |
| NativeAOT, .NET 10, linux-x64: growth of the executable, including the generated code of one small class | $\color{#960000}\text{3.40 MB}$ | $\color{#009600}\textbf{1.82 MB}$ | $\color{#435300}\text{2.53 MB}$ |
| NuGet download, not deployed as a whole | $\color{#009600}\textbf{1,436.1 KB}$ | $\color{#108600}\text{1,601.4 KB}$ | $\color{#960000}\text{3,020.8 KB}$ |

- **Debug symbols:** on .NET 8 and later, LsMsgPack's dlls include 140.3 KB of embedded debug symbols and the other two libraries' none. Without those LsMsgPack would be about 726 KB.
- **.NET Framework:** much of the difference is framework packages such as `System.Text.Json` and `System.Collections.Immutable`, which your app may already deploy.
- **NativeAOT:** the executable only holds the code an app reaches, so a real app's numbers will differ. MessagePack-CSharp was measured with its options for NativeAOT (`MessagePackSerializerOptions.DefaultAot`); with its default options, which are meant for a JIT, publishing reports trim and AOT warnings and the app is larger. None of the three apps gave warnings.
- **NuGet download:** the packages of the .NET 10 dependency tree, with all their target frameworks, analyzers and generators.

## Benchmark: invoices

100 invoices with strings, decimals, `DateTime`s, a `Guid`, enums, a nested customer and 3-24 lines each. The time is for 20 rounds of `Serialize` to a `byte[]` or `Deserialize` from one, with the speed relative to System.Text.Json.

| Setup | Size | Write | Read |
|---|---|---|---|
| System.Text.Json | 330.6 KB (100%) | 15.89 ms | 29.63 ms |
| **Arrays** |  |  |  |
| MessagePack-CSharp, `[Key(n)]`, generated | $\color{#009600}\textbf{107.4 KB (32\%)}$ | $\color{#4B4B00}\text{6.19 ms (2.6x)}$ | $\color{#177F00}\text{7.59 ms (3.9x)}$ |
| MessagePack-CSharp, also native Guid and decimal | $\color{#356100}\text{200.6 KB (61\%)}$ | $\color{#118500}\text{3.13 ms (5.1x)}$ | $\color{#039300}\text{4.80 ms (6.2x)}$ |
| Nerdbank.MessagePack, `PerfOverSchemaStability`, generated shapes | $\color{#356100}\text{200.6 KB (61\%)}$ | $\color{#385E00}\text{5.19 ms (3.1x)}$ | $\color{#494D00}\text{14.39 ms (2.1x)}$ |
| LsMsgPack, `MessagePackCSharp()` preset (MessagePack-CSharp's bytes) | $\color{#009600}\textbf{107.4 KB (32\%)}$ | $\color{#128400}\text{3.19 ms (5.0x)}$ | $\color{#0C8A00}\text{6.01 ms (4.9x)}$ |
| LsMsgPack, no schema | $\color{#267000}\text{175.3 KB (53\%)}$ | $\color{#009600}\textbf{2.26 ms (7.0x)}$ | $\color{#009600}\textbf{4.39 ms (6.7x)}$ |
| the same, generated |  | $\color{#019500}\text{2.30 ms (6.9x)}$ | $\color{#019500}\text{4.52 ms (6.6x)}$ |
| LsMsgPack, default options (indexed schema) | $\color{#3D5900}\text{215.6 KB (65\%)}$ | $\color{#0E8800}\text{2.97 ms (5.4x)}$ | $\color{#009600}\text{4.43 ms (6.7x)}$ |
| the same, generated |  | $\color{#0E8800}\text{3.00 ms (5.3x)}$ | $\color{#029400}\text{4.62 ms (6.4x)}$ |
| **Maps** |  |  |  |
| MessagePack-CSharp, `keyAsPropertyName`, generated | $\color{#613500}\text{278.9 KB (84\%)}$ | $\color{#633300}\text{7.43 ms (2.1x)}$ | $\color{#217500}\text{8.98 ms (3.3x)}$ |
| Nerdbank.MessagePack, defaults, generated shapes | $\color{#960000}\text{372.1 KB (113\%)}$ | $\color{#6B2B00}\text{7.85 ms (2.0x)}$ | $\color{#900600}\text{24.22 ms (1.2x)}$ |
| LsMsgPack, `MessagePackCSharp()` preset (MessagePack-CSharp's bytes) | $\color{#613500}\text{278.9 KB (84\%)}$ | $\color{#405600}\text{5.59 ms (2.8x)}$ | $\color{#0F8700}\text{6.39 ms (4.6x)}$ |
| LsMsgPack, property names | $\color{#762000}\text{315.1 KB (95\%)}$ | $\color{#257100}\text{4.19 ms (3.8x)}$ | $\color{#039300}\text{4.77 ms (6.2x)}$ |
| the same, generated |  | $\color{#296D00}\text{4.42 ms (3.6x)}$ | $\color{#069000}\text{5.25 ms (5.6x)}$ |
| LsMsgPack, indexed schema | $\color{#445200}\text{227.4 KB (69\%)}$ | $\color{#148200}\text{3.29 ms (4.8x)}$ | $\color{#039300}\text{4.77 ms (6.2x)}$ |
| **Without attributes or generated code (maps)** |  |  |  |
| MessagePack-CSharp, contractless | $\color{#613500}\text{278.9 KB (84\%)}$ | $\color{#960000}\text{10.07 ms (1.6x)}$ | $\color{#4A4C00}\text{14.53 ms (2.0x)}$ |
| Nerdbank.MessagePack, reflection | $\color{#960000}\text{372.1 KB (113\%)}$ | $\color{#771F00}\text{8.48 ms (1.9x)}$ | $\color{#960000}\text{25.02 ms (1.2x)}$ |

- **Size depends mostly on decimals and Guids.** MessagePack-CSharp's default writes them as text (`"123.45"` is 7 bytes, a binary decimal 18), which makes it the smallest here. LsMsgPack's own arrays are smaller than the native rows because it writes a zero decimal as nil. The indexed schema costs 12 percentage points on these arrays.
- **Writing:** LsMsgPack was the fastest on arrays and on maps. On arrays without a schema it was 1.4x as fast as MessagePack-CSharp with native Guids and decimals (2.26 ms against 3.13 ms) and 2.3x as fast as Nerdbank.MessagePack, with a 13% smaller payload; with the schema (default options) about as fast as MessagePack-CSharp (2.97 ms). On maps keyed by property names it was 1.8x as fast as MessagePack-CSharp, and with the indexed schema, which leaves the names out, 2.3x. LsMsgPack compiles its writers at runtime (after 1000 objects of a class, see [the source generator](SourceGenerator.md)), so generated code writes about as fast: here 1-2% slower on arrays and 5% slower with property names.
- **Reading:** LsMsgPack was the fastest, on arrays only just: 4.39 ms against 4.80 ms for MessagePack-CSharp with native Guids and decimals (3.3x as fast as Nerdbank.MessagePack). On maps keyed by property names it was 1.9x as fast as MessagePack-CSharp, 1.7x with generated code. LsMsgPack compiles its readers at runtime too (after 1000 objects of a class). The generated code read arrays 3-4% and maps 10% slower here, where all setups share one process and its JIT profile.
- **Same bytes:** LsMsgPack's preset wrote MessagePack-CSharp's arrays 1.9x and its maps 1.3x as fast, and read them 1.3x and 1.4x as fast.
- **Allocations** were about the same for all MsgPack setups: roughly the payload when writing, the objects (4.5 KB per invoice) when reading.

## Benchmark: game messages

A 16 player game: each tick a client sends its state (14 numbers, with two `Vec3` struct properties) and receives a snapshot of the 15 other players. The times are per message, for `Serialize` to a new `byte[]` and `Deserialize` from one. Schema reference rows share the schemas once when connecting (`SchemaStore`), and write 18 bytes per message instead of the inline schema.

| Setup | Size: state / snapshot | State: write / read | Snapshot: write / read |
|---|---|---|---|
| System.Text.Json | 190 B / 2,928 B | 1,297 / 1,437 ns | 18.53 / 21.31 µs |
| **Arrays** |  |  |  |
| MessagePack-CSharp, `[Key(n)]`, generated | $\color{#0A8C00}\text{51 B}$ / $\color{#0B8B00}\text{775 B}$ | $\color{#009600}\textbf{46}$ / $\color{#019500}\text{81 ns}$ | $\color{#009600}\textbf{0.43}$ / $\color{#059100}\text{1.16 µs}$ |
| Nerdbank.MessagePack, `PerfOverSchemaStability`, generated shapes | $\color{#0A8C00}\text{51 B}$ / $\color{#0B8B00}\text{775 B}$ | $\color{#415500}\text{140}$ / $\color{#2D6900}\text{231 ns}$ | $\color{#554100}\text{2.19}$ / $\color{#2C6A00}\text{3.15 µs}$ |
| LsMsgPack, `MessagePackCSharp()` preset (MessagePack-CSharp's bytes) | $\color{#0A8C00}\text{51 B}$ / $\color{#0B8B00}\text{775 B}$ | $\color{#059100}\text{53}$ / $\color{#009600}\textbf{79 ns}$ | $\color{#039300}\text{0.50}$ / $\color{#009600}\textbf{0.93 µs}$ |
| LsMsgPack, no schema | $\color{#009600}\textbf{45 B}$ / $\color{#009600}\textbf{690 B}$ | $\color{#0A8C00}\text{61}$ / $\color{#019500}\text{84 ns}$ | $\color{#098D00}\text{0.61}$ / $\color{#019500}\text{0.99 µs}$ |
| the same, generated |  | $\color{#0D8900}\text{65}$ / $\color{#039300}\text{90 ns}$ | $\color{#0C8A00}\text{0.68}$ / $\color{#039300}\text{1.07 µs}$ |
| LsMsgPack, schema reference | $\color{#1E7800}\text{63 B}$ / $\color{#029400}\text{708 B}$ | $\color{#1C7A00}\text{86}$ / $\color{#098D00}\text{109 ns}$ | $\color{#108600}\text{0.77}$ / $\color{#049200}\text{1.14 µs}$ |
| the same, generated |  | $\color{#1E7800}\text{89}$ / $\color{#0B8B00}\text{117 ns}$ | $\color{#128400}\text{0.80}$ / $\color{#069000}\text{1.24 µs}$ |
| LsMsgPack, default options (indexed schema) | $\color{#8F0700}\text{131 B}$ / $\color{#118500}\text{826 B}$ | $\color{#306600}\text{116}$ / $\color{#098D00}\text{110 ns}$ | $\color{#138300}\text{0.82}$ / $\color{#049200}\text{1.15 µs}$ |
| the same, generated |  | $\color{#356100}\text{122}$ / $\color{#0B8B00}\text{116 ns}$ | $\color{#177F00}\text{0.90}$ / $\color{#069000}\text{1.24 µs}$ |
| LsMsgPack, default options, `System.Numerics.Vector3` properties | $\color{#960000}\text{135 B}$ / $\color{#128400}\text{831 B}$ | $\color{#356100}\text{123}$ / $\color{#0B8B00}\text{115 ns}$ | $\color{#168000}\text{0.88}$ / $\color{#078F00}\text{1.26 µs}$ |
| the same, generated |  | $\color{#385E00}\text{127}$ / $\color{#0C8A00}\text{120 ns}$ | $\color{#187E00}\text{0.93}$ / $\color{#088E00}\text{1.33 µs}$ |
| LsMsgPack, default options, `[DataMember]` fields | $\color{#930300}\text{133 B}$ / $\color{#118500}\text{829 B}$ | $\color{#356100}\text{122}$ / $\color{#0B8B00}\text{115 ns}$ | $\color{#168000}\text{0.88}$ / $\color{#078F00}\text{1.26 µs}$ |
| the same, generated |  | $\color{#366000}\text{124}$ / $\color{#0C8A00}\text{118 ns}$ | $\color{#187E00}\text{0.92}$ / $\color{#078F00}\text{1.30 µs}$ |
| **Maps** |  |  |  |
| MessagePack-CSharp, `keyAsPropertyName`, generated | $\color{#821400}\text{123 B}$ / $\color{#960000}\text{1,890 B}$ | $\color{#0B8B00}\text{62}$ / $\color{#108600}\text{132 ns}$ | $\color{#0F8700}\text{0.75}$ / $\color{#138300}\text{1.89 µs}$ |
| Nerdbank.MessagePack, defaults, generated shapes | $\color{#821400}\text{123 B}$ / $\color{#960000}\text{1,890 B}$ | $\color{#960000}\text{263}$ / $\color{#960000}\text{587 ns}$ | $\color{#960000}\text{3.55}$ / $\color{#960000}\text{8.48 µs}$ |
| LsMsgPack, property names | $\color{#6C2A00}\text{110 B}$ / $\color{#7F1700}\text{1,703 B}$ | $\color{#1C7A00}\text{87}$ / $\color{#098D00}\text{111 ns}$ | $\color{#197D00}\text{0.95}$ / $\color{#088E00}\text{1.35 µs}$ |
| the same, generated |  | $\color{#2A6C00}\text{107}$ / $\color{#0E8800}\text{125 ns}$ | $\color{#276F00}\text{1.24}$ / $\color{#0D8900}\text{1.58 µs}$ |
| LsMsgPack, property names, `[DataMember]` fields | $\color{#6C2A00}\text{110 B}$ / $\color{#7F1700}\text{1,703 B}$ | $\color{#1C7A00}\text{87}$ / $\color{#098D00}\text{111 ns}$ | $\color{#1C7A00}\text{1.02}$ / $\color{#098D00}\text{1.39 µs}$ |

- **Arrays:** MessagePack-CSharp wrote the fastest: 46 ns per state and 0.43 µs per snapshot, against 53 ns and 0.50 µs for LsMsgPack's preset with the same bytes, and 61 ns and 0.61 µs for its own arrays without a schema. They read a state about as fast (81 against 79 ns), and LsMsgPack read a snapshot 1.25x as fast with the preset (0.93 against 1.16 µs). With the inline schema in every message (default options) LsMsgPack took 2.5x (state) and 1.9x (snapshot) as long to write as MessagePack-CSharp, and 1.4x and about as long to read.
- **Maps:** MessagePack-CSharp wrote the fastest: 62 ns per state against LsMsgPack's 87 ns, and 0.75 against 0.95 µs per snapshot. LsMsgPack read faster: 1.2x for a state (111 against 132 ns) and 1.4x for a snapshot (1.35 against 1.89 µs).
- **LsMsgPack's generated code** was slower than the code it compiles at runtime: 3-11% on arrays, and on maps 23-30% writing and 13-17% reading.
- **Strings:** one small object of six strings (not in the tables) took MessagePack-CSharp 81 ns to write and 135-137 ns to read, and LsMsgPack 83-84 and 176-181 ns (arrays without a schema).
- **`Vector3` and fields:** with `System.Numerics.Vector3` (written by its public fields) or `[DataMember]` fields instead of properties, LsMsgPack wrote and read about as fast as with the `Vec3` properties (0-10% slower). Their sizes differ only by the type names in the indexed schema. Keyed by property names, the fields are the same bytes as the properties.
- **Leave the inline schema out of small messages.** It writes the names in every message: 131 B per state against 45 B. Use arrays without a schema, or a schema reference to keep reading by name across versions.
- **Size:** LsMsgPack's arrays are the smallest because a zero is written as nil. As a side effect, `-0.0` reads back as `0.0`. The other two keep the sign.
- **Allocations:** writing to a reused buffer allocated 0 B in every MsgPack setup (an `ArrayBufferWriter<byte>`). Reading allocated the same in all of them (64 B per state, 1,168 B per snapshot). With `Vec3` as a class, LsMsgPack allocated more when reading (120 B and 2,008 B) and took up to 1.3x as long.
- **JSON** took 18-43x as long as MessagePack-CSharp's arrays, with payloads 3.7x as large.

## How it was measured

- **Versions:** MessagePack-CSharp 4.1.2, Nerdbank.MessagePack 1.4.108 (PolyType 1.4.1), and LsMsgPack built from this repository, December 2026.
- **Setups:** each library's fastest documented setup that the test covers (LsMsgPack's rows without generated code are measured after it compiled its writers and readers, see [the source generator](SourceGenerator.md)), with default (trusted data) security and no compression. The test checks every round trip, and that the `MessagePackCSharp()` preset writes MessagePack-CSharp's bytes.
- **Timing:** Intel i7-7700K, Linux, .NET 10.0.16, Release build. `Stopwatch` rather than BenchmarkDotNet, the fastest of 7 interleaved passes per run, and the tables have the medians of three runs. Between the runs the times in the tables varied by at most 8%, except LsMsgPack's generated invoice writes with the default options (2.62-3.04 ms) and Nerdbank.MessagePack's array writes of a game state (139-155 ns). Placement in memory can move such times by 10-20% with the same build. All setups share one process and its JIT profile, so running each library alone can give different numbers.
- **Not measured:** the other libraries under NativeAOT (LsMsgPack's NativeAOT speed: [SourceGenerator.md](SourceGenerator.md#measurements)), the `IBufferWriter<byte>` and `Stream` overloads for invoices (the other two libraries are built around `IBufferWriter<byte>`), large binary data, deep nesting, polymorphic lists, `UntrustedData` security, and reading from a slice of a larger buffer.
- **Package size:** a minimal console app per library with one small class that writes and reads it, published framework-dependent in Release. The sizes are the dlls of the published folder, without the app's own. The NativeAOT row subtracts the size of an app without a serializer. The apps ran on .NET 8, .NET 10 and NativeAOT; the .NET Framework row counts the published files only. KB and MB are 1,000 and 1,000,000 bytes.

To run the benchmarks:

```bash
dotnet test LsMsgPackInteropTests/LsMsgPackInteropTests.csproj -c Release --filter "FullyQualifiedName~BenchmarkLibraries|FullyQualifiedName~BenchmarkGame" --logger "console;verbosity=detailed"
```
