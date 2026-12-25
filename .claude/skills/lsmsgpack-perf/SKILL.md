---
name: lsmsgpack-perf
description: Measure and verify performance changes to the LsMsgPackDebug and LsMsgPack serializers (and LsMsgPack.Core and the web formatters they share), and to what the explorers do when they open data (LsMsgPack.Inspector, ObjectDebugger). Use before and after optimizing or refactoring anything in LsMsgPackDebug, LsMsgPack, LsMsgPackCore, the formatters (packing, unpacking, the indexed schema, property access, caches), ObjectDebugger or LsMsgPack.Inspector, to profile with perf, to A/B benchmark against master and to prove the serialized bytes, round trips and the explorers' models are unchanged.
---

# Performance work on LsMsgPack

Two questions for every change: **is it faster** (A/B against a base build, same machine, same session) and **is the output unchanged** (byte and round trip equivalence against the base). The scripts in `scripts/` build both harnesses from the working tree ("new") and a git ref ("base").

## Memory: run builds and harnesses through `scripts/limit.sh`

The machine has 16 GB (7 GB until 2026-11-29, when the crashes below happened). When it runs out, the kernel's OOM killer picks VS Code's processes (their `oom_score_adj` is 300) rather than the dotnet process that used the memory, and systemd then stops VS Code's whole scope: the terminals, Claude Code and every build with it. `scripts/limit.sh [-m 3G] [-s 256M] <command...>` runs the command in a systemd scope of its own with `MemoryMax`/`MemorySwapMax` and `oom_score_adj` 1000: running out kills that command only (exit 137), .NET sees the limit (its GC heap limit is 75% of it), and if the machine runs out anyway the command goes first. Use it for every `dotnet build`/`test`, setup script and harness run, still one dotnet step per command (`-nr:false`):

```bash
.claude/skills/lsmsgpack-perf/scripts/limit.sh -m 3G dotnet build X.csproj -c Release -nr:false
ONLY="webmany equiv" .claude/skills/lsmsgpack-perf/scripts/limit.sh -m 3G .claude/skills/lsmsgpack-perf/scripts/fast/setup.sh <work dir> HEAD
```

## Setup (once per base)

```bash
.claude/skills/lsmsgpack-perf/scripts/setup.sh <work dir> [base ref, default origin/master]
```

Use a work dir **outside the repository** (e.g. the session scratchpad). It extracts the base library with `git archive` into `<work dir>/baseline` and builds four console projects: `bench-new`, `bench-base`, `equiv-new`, `equiv-base`. Run setup again when the base should change (e.g. after master moved), and delete `<work dir>/base.txt` so the base output is regenerated.

## Equivalence (must stay identical)

```bash
.claude/skills/lsmsgpack-perf/scripts/compare.sh <work dir>   # ~35 s, rebuilds equiv-new
```

`Equiv.cs` serializes ~90 edge case values (all integer sizes and boundaries, strings up to 70000 chars, bin, floats, NaN, decimals, DateTimes before/after the timestamp ranges, enums of several underlying types, arrays/maps over 65535 entries, nested objects, a custom property id resolver) for all `EndianAction` × `DynamicallyCompact` × `UseIndexedSchema` settings, and prints the bytes (hashes for large ones), the typed round trip and the raw `MsgPackItem` tree (strings over 40 chars as their start, length and a hash of all their chars). It warms up first, so the recorded pass uses the bound property delegates (see `PropertyAccessor`).

An intended format change shows up as a diff: check that only the expected lines differ, and mention it in the commit message. Add a case to `Equiv.cs` when a change touches something the corpus does not cover (and rerun setup, the base must run the same program).

## Benchmark

```bash
.claude/skills/lsmsgpack-perf/scripts/bench.sh <work dir> [seconds per run=8] [repeats=2]
```

Alternates base and new runs of the invoice model (same model and data as the `BenchmarkInvoices` unit test) and prints the fastest write and read of 20 rounds × 100 invoices, for the indexed schema and property names. Direct use:

```bash
dotnet <work dir>/bench-new/bin/Release/net8.0/bench-new.dll both 10 indexed          # write|read|both, seconds, indexed|named
dotnet <work dir>/bench-new/bin/Release/net8.0/bench-new.dll both 10 named nocompile  # without bound property delegates (A/B in one build)
dotnet <work dir>/bench-new/bin/Release/net8.0/bench-new.dll phases 1                 # tree build vs ToBytes vs raw Unpack
```

It also counts first chance exceptions, which should stay 0.

The numbers for the user come from the unit test (their table format):

```bash
dotnet test LsMsgPackUnitTests/LsMsgPackUnitTests.csproj -c Release --filter "TestCategory=Benchmark" --logger "console;verbosity=detailed"
```

## LsMsgPack, Core and the formatters (`scripts/fast/`)

The same approach for LsMsgPack, with System.Text.Json as the baseline. A change to Core needs both harnesses (LsMsgPackDebug's above and these).

```bash
.claude/skills/lsmsgpack-perf/scripts/fast/setup.sh <work dir> [base ref]     # bench-, equiv- and web- new/base (the base gets LsMsgPack, Core, LsMsgPackDebug and LsMsgPackFormatters)
.claude/skills/lsmsgpack-perf/scripts/fast/compare.sh <work dir>              # ~15 s, 97k lines: must stay identical
.claude/skills/lsmsgpack-perf/scripts/fast/bench.sh <work dir> write 5 2 "ls-default ls-map-named"   # alternating base/new
dotnet <work dir>/bench-new/bin/Release/net8.0/bench-new.dll table 3        # all candidates vs System.Text.Json (invoices)
dotnet <work dir>/bench-new/bin/Release/net8.0/bench-new.dll small 1.5      # per call cost: one Address
dotnet <work dir>/web-new/bin/Release/net8.0/web-new.dll 3                  # end to end: ASP.NET Core TestServer, GET/POST an invoice, JSON vs the formatters
```

- `LsShapes.cs` (`dotnet <work dir>/shapes-new/bin/Release/net8.0/shapes-new.dll [seconds per pass] [name filter] [passes]`, also `shapes-base`): what the invoices do not have: dictionaries, sets and collections declared as interfaces, polymorphic lists, `object` properties, arrays and lists of numbers (int, long, float, double, short, uint), non-ASCII strings (Cyrillic, names with accents, 10k chars), bools, dates, Guids and decimals, large values, struct roots. Write and read per call, allocated bytes and size, System.Text.Json next to it. Run it for a change to a per-value path, and look here first for a new round: this is where the last one found the most.
- `LsGame.cs` (`dotnet <work dir>/game-new/bin/Release/net8.0/game-new.dll [seconds per pass] [candidate or prefix*] [passes]`, also `game-base`): the LsMsgPack rows of `BenchmarkGame` (small messages of numbers, a struct property, `noschema`, `reference`, `default`, `names`, `indexed` and `indexed-ref` (maps with the schema, not in `BenchmarkGame`), `preset`, `-class`, `-gen`; `fields-*` with `[DataMember]` fields and `vector3-*` with `System.Numerics.Vector3` when the tree serializes fields: only in `game-new` until the base does), six operations per candidate, per-call costs show here. `one <candidate> <ws|rs|ss|wn|rn|sn> <seconds>` runs one operation for perf: `HARNESS=game fast/prof.sh <work dir> <out> one noschema wn 6`.
- `LsMany.cs` (`dotnet <work dir>/many-new/bin/Release/net8.0/many-new.dll [seconds per measurement] [names|inline|reference]`, also `many-base`): many root types in turn, as a server with hundreds of endpoints sees them: 200 generated root types (`many-types.sh`, run by setup.sh) with a nested class they all have, written (`Serialize<T>` into an `ArrayBufferWriter`) and read, each type alone, uniformly in turn, skewed (10 types 80% of the calls) and by 4 threads on one serializer; ns and B per call. Run it for a change to a cache of the root types, schemas, sessions or the plans' bindings: a fixed ring of 8 entries looked good with 2 types and allocated on every miss with 200 (more than the single entry before it). `one <setup> <write|read> <s> [uniform|skewed]` for perf: `HARNESS=many fast/prof.sh <work dir> <out> one inline read 8`.
- `LsEquiv.cs` writes and reads ~195 values (the corpus of `Equiv.cs`, non-ASCII strings around the string header sizes and the decode buffers (256 and 1M chars), longer strings printed with a hash of all their chars, polymorphic and `[DefaultValue]` objects, invoices) (also dictionaries, sets and interface typed collections with runtime types of all kinds, arrays, lists and sets of numbers, bools, Guids, decimals and dates with every format and its boundaries, and ~85 pieces of odd data (other formats, values that end early, timestamps) (also strs that are not UTF-8) read into 27 collection types and a class of them in 6 configurations, printing the value or the error) in 61 configurations: every `EndianAction` × `DynamicallyCompact` × layout × names/inline/reference (× `TrimTrailingNulls`), the presets, `AddTypeIdOption.Always`, a custom property id resolver, streams, and the HTTP serializer with and without negotiation. Add a case when a change touches something it does not cover, and run setup again (the base must run the same program).
- `LsBench.cs` candidates: `stj`, `ls-default`, `ls-map-indexed`, `ls-map-reference`, `ls-map-named`, `ls-arr-indexed`, `ls-arr-reference`, `ls-arr-noschema`, `ls-mpcsharp`, `http-lsmsgpack`, `http-lsmsgpack-ref`, `http-plain`, `http-plain-camel` (camelCase keys, read ignoring case), `http-plain-camel-all` (the same with the default values too, as the TypeScript client writes plain objects), and reading with an `out ReadDifferences` (`ls-report-default`, `ls-report-map-indexed`, `ls-report-map-reference`, `ls-report-map-named`: the cost of the reporting path on matching data, left out when the base has no such overload), and with the code of the source generator (`gen-default`, `gen-map-indexed`, `gen-map-named`, `gen-arr-indexed`, `gen-arr-reference`, `gen-arr-noschema`: `BenchContext`, compiled with `GENERATED` when the tree has `LsMsgPack.Generator`, so only in `bench-new` until the base has it). The `lt-*` candidates keep the runtime's plans (the context is not registered). Modes `write|read|both <candidate> <s>`, `small1 <candidate> <s>`, `table <s> [prefix]`, `small <s> [prefix]`.
- Environment: `LT_COMPILE_AFTER=n` (compiled writers and readers after n objects, 0 at once, -1 never), `LT_REFERENCES=None|IgnoreCycles|Preserve` (`Default_ReferenceHandling` for every candidate: the cost of tracking, A/B within one build). A base without the option ignores them.
- The `table` mode runs all candidates in one process, their numbers differ a bit from single candidate runs (shared JIT profile): compare base and new the same way.
- Shared caches: also check a change with several threads on one serializer and alternating root types (a scratch program, compare with the single threaded bytes and values).

- `WebMany.cs` (`dotnet <work dir>/webmany-new/bin/Release/net8.0/webmany-new.dll [seconds per row=3] [host=minimal,mvc] [format=json,ls,ls-inline,msgpack] [pick=uniform,skewed,one] [clients=1,8,32]`, also `webmany-base`; `ONLY=webmany` for setup.sh): end to end with many endpoints, a backend in the Vertical Slice Architecture (`webmany-types.py`, run by setup.sh: 200 slices, each a static class with its own nested `Request`/`Response`/`Item` classes (200 classes named `Response`), shared kernel types, list roots, widths up to 60 properties, lists up to 100 items; even slices GET, odd ones POST; minimal APIs with `MsgPackBody<T>`/`MsgPackResults` at `/s/<area>/<name>`, MVC controllers at `/m/...`) on TestServer with server GC, called by parallel clients that pick endpoints at random (`uniform`, `skewed`: 10 endpoints 80%, `one`). Formats: `json`, `ls` (x-lsmsgpack through `LsMsgPackSchemaHandler`: negotiated), `ls-inline` (no handler: every schema inline), `msgpack`. Per row req/s, wall and **CPU µs per request** (process CPU / requests: client, TestServer and server together), KB allocated, GCs, bytes per response, % of responses with a schema reference. The CPU time includes the thread pool's spinning, which varies by ±4 µs from run to run: set `DOTNET_ThreadPool_UnfairSemaphoreSpinLimit=0` for A/B runs, rows of 4 s, alternate base/new. Run it in a scope of 2.5 GB (peak ~650 MB). `one <host> <format> <pick> <clients> <seconds>` for perf; the warm-up takes ~8 s, so record with `perf record -D 9000` (the profile otherwise shows QuickJitted frames and the schema growth path of the warm-up). What it showed (2026-11-15): the serializer is ~15% of a request (write 10%, read 5%), the rest ASP.NET Core, TestServer and HttpClient; with 200 endpoints LsMsgPack loses less than System.Text.Json against one endpoint (inline 27 → 42 µs, JSON 28 → 58 µs, bigger bodies included); the schemas the client advertises decide the negotiated rows (see `LsMsgPackFormatters/CLAUDE.md`, "Cost of negotiation per request": the most recent 32 gave 16% references with 200 endpoints, per route 100%).

## LsMsgPack.Data and streaming (`scripts/data/`)

```bash
.claude/skills/lsmsgpack-perf/scripts/data/setup.sh <work dir> [base ref]           # bench-new and bench-base (the base needs LsMsgPack.Data)
.claude/skills/lsmsgpack-perf/scripts/data/ab.sh <work dir> all 2 2                  # alternating base/new: ns and bytes per row of every mode
.claude/skills/lsmsgpack-perf/scripts/data/prof.sh <work dir> sread stream-read 8    # perf, as fast/prof.sh
dotnet <work dir>/bench-new/bin/Release/net8.0/bench-new.dll percall                 # closures of the assemblies, bytes/ns per Serialize/Deserialize of one object
dotnet <work dir>/bench-new/bin/Release/net8.0/bench-new.dll allocs stream-read      # allocated types (sampled)
```

`DataBench.cs` (its header lists the modes): `MsgPackDataReader` over a dump, `ReadRows`/`SerializeRows`/`WriteTable` on the tests' in-memory reader, and `WriteObject`/`ReadObject`(`Async`) per element of a head's body against `Serialize`/`Deserialize` of the whole list. It discards results (no retention), so its numbers are lower than `BenchmarkRows` (the docs' numbers), which keeps the lists of a pass. The equivalence of the stream bytes is checked by the tests (`StreamWriterReaderTests`, `StreamReaderAsyncTests`, `SerializeRowsTests`), not by a harness.

## The explorers (`scripts/explorer/`)

What the explorers do when they open data: `InspectorDocument.Load` (the Avalonia explorer and the VS Code/Rider server `LsMsgPackInspector`): `UnpackMultiple` with `PreservePackages`, the tree model (properties of the displayed items), `MsgPackValidation` of the displayed items, `ObjectAssessment`, the reconstruction (`RootObject`) and `PayloadValidation`, the objects model. The data: 2000 invoices indexed (3.3 MB) and as maps with names (6.1 MB), 20000 small dictionaries (0.8 MB), 20000 invoices (34 MB), `AllSmallTypes.MsgPack`; written once into `<work dir>/explorer-data` by the new build.

```bash
.claude/skills/lsmsgpack-perf/scripts/limit.sh -m 3G .claude/skills/lsmsgpack-perf/scripts/explorer/setup.sh <work dir> [base ref]   # explorer-new and explorer-base, the data
.claude/skills/lsmsgpack-perf/scripts/limit.sh -m 8G .claude/skills/lsmsgpack-perf/scripts/explorer/compare.sh <work dir>         # LoadResult (JSON), searches, assessments of ~18 payloads x 3 limits x "keep processing": must stay identical
.claude/skills/lsmsgpack-perf/scripts/limit.sh -m 6G .claude/skills/lsmsgpack-perf/scripts/explorer/ab.sh <work dir> 8 2         # alternating base/new, ms per Load (limit 1000 and none)
dotnet <work dir>/explorer-new/bin/Release/net8.0/explorer-new.dll phases <work dir>/explorer-data 2   # medians per phase
dotnet <work dir>/explorer-new/bin/Release/net8.0/explorer-new.dll alloc <work dir>/explorer-data     # MB allocated and kept alive per phase
dotnet <work dir>/explorer-new/bin/Release/net8.0/explorer-new.dll types <work dir>/explorer-data inv-names   # allocations by type per phase
dotnet <work dir>/explorer-new/bin/Release/net8.0/explorer-new.dll stall <work dir>/explorer-data inv-indexed 1000 15   # longest gaps of a 1 ms ticker thread (a UI thread's view)
```

- **The GC is most of a load.** The tree survives while it is built, so every gen0 and gen1 collection copies what was built since the last one; with background GC (the default) the gen0 budget is capped at about 6 MB. A load of the indexed invoices (1000 items displayed) took ~410 ms, ~190 ms with `DOTNET_GCgen0size=0x20000000`. Count what stays alive (`alloc`), not only what is allocated: the item tree (14-15 bytes per byte of data), the `Node`s and the reconstructed objects (dropped after the load, but alive through it).
- `DOTNET_GCgen0size` works only as an environment variable (not as `System.GC.Gen0Size` or `GCgen0size` in runtimeconfig.json), `GCSettings.LatencyMode = Batch` at runtime changes nothing. `System.GC.Concurrent: false` (`ConcurrentGarbageCollection`) halves a load but stalls a UI thread for the length of each collection (140 ms with 0.8 MB of data, 1.4-1.7 s with 34 MB) and grows the peak memory (200 MB to 990 MB RSS for 0.8 MB of data): not for the Avalonia explorer, and not clearly worth it for the servers.
- With no display limit the time goes to the tree model: properties (`PropModel`) and `ToString` of every item.
- Profile with `perf` as below, `load <dir> <file> <limit> <seconds>` runs Load in a loop; with a big gen0 the profile shows the code instead of the GC.

## Pitfalls

- **Noise.** The same run varies 5-10% on this kind of machine. Alternate base/new, repeat, compare ranges, and do not claim a gain smaller than the noise. The System.Text.Json row in the unit test output shows how noisy a run was.
- **Warm-up.** Discard the first rounds (tiered JIT, caches, type resolution). The harness already skips 2. A scratch benchmark has to run past tiering (some seconds: the JIT promotes after a 100 ms delay): one of about 100 ms made generated structs look 1.45x slower where they are 0.8x.
- **The invoices are small classes (10-15 properties).** Real models can have 100-200. Costs per call that grow with the class don't show up in the invoices: `ReadValue` zeroing its frame per value made generated maps 1.55x slower on a class of 114 properties and looked fine here. For a change to the generator or a per-value path, also measure a wide class in the map layout (`Generic()` preset), and the cold start in a fresh process with a large context (load, first write, first read).
- **Generated code only runs optimized in a Release build of the model's assembly**, and `PublishAot` in a project also turns off dynamic code in a plain `dotnet build` of it (`IsDynamicCodeSupported: false` in the runtimeconfig): pass `-p:PublishAot=false` for JIT numbers.
- **Retention distorts.** Keeping thousands of results alive (e.g. collecting all trees in an array) adds gen2 GC cost that the real workload does not have. Discard results inside timing loops.
- **Microbenchmarks** (a small console project referencing the library, `Stopwatch` over 1-3 million calls after a warm-up) are the reliable way to find out what a single piece costs. Internal members can be reached by reflection (`typeof(MsgPackSerializer).GetMethod("WithSchema", BindingFlags.NonPublic | BindingFlags.Static)`), `IndexedSchemaTypeResolver.GetComplex/Pack/Unpack` are public.
- **One-time costs matter** for a library that is often used for small messages: check the per call overhead too (e.g. serialize an object with one int), and weigh setup costs (compiling, reflection) against the per call gain. Expression.Compile costs ~300 µs per delegate, `Delegate.CreateDelegate` ~6 µs, a reflection property get ~30-60 ns.
- **Types in a harness** that are deserialized as elements of a collection need `MsgPackSerializer.CacheAssemblyTypes(typeof(T))`, and their short names must be unique among the cached assemblies (see LsMsgPackCore/CLAUDE.md, "Type names are short").

## Profiling

- `dotnet-trace` can be installed without touching the user's global tools: `dotnet tool install dotnet-trace --tool-path <scratch>/tools`, then `DOTNET_ROOT=/usr/lib/dotnet <scratch>/tools/dotnet-trace collect --format Speedscope --profile dotnet-sampled-thread-time -- dotnet <harness.dll> read 12` (on Linux `cpu-sampling` only works with `collect-linux`).
- On Linux its sampled stacks were **unreliable at the leaf** (time attributed to frames like `RuntimeType.GetGenericArguments`, `List..ctor` or `MpInt.SetEnumVal` that microbenchmarks proved cheap), also with `DOTNET_TieredCompilation=0`. Use it for a rough picture only, and confirm every hotspot with a microbenchmark or an A/B run before optimizing.
- **`perf` is the tool** (accurate, used for the October 2026 LsMsgPack round on a physical machine): `scripts/fast/prof.sh <work dir> <out> <bench args>`. It needs `DOTNET_PerfMapEnabled=1` **and** `DOTNET_EnableWriteXorExecute=0`: with W^X (the default since .NET 7) the JIT code runs from a double mapping (`memfd:doublemapper`) that the perf map does not cover, so every frame shows up as a bare address. Self time is attributed to the caller of whatever the JIT inlined (guarded devirtualization inlines virtual calls), so a big self time can be its callees: confirm with a microbenchmark.
- `perf` needs `kernel.perf_event_paranoid` ≤ 1. Only the user can change that (`sudo sysctl kernel.perf_event_paranoid=1`, it resets on reboot), ask instead of working around it.
