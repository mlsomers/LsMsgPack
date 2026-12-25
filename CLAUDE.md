# LsMsgPack

MsgPack serializer for .NET classes (like the xml and json serializers) with an optional indexed schema and type ids for polymorphic object models, plus MsgPack explorer/debugging tools. Published on nuget.org (the libraries, the formatters, `LsMsgPack.Mcp`, `LsMsgPack.TypeScript`) and npm (`@lsmsgpack/client`) without known users yet, so **breaking changes are allowed** until there are signs of real use (the maintainer's decision): better defaults, behavior and format changes may go in, stated explicitly, the maintainer decides on them. Compatibility code for data of released versions stays only as a last resort in a slow path; remove it when it costs anything on a main path. Docs and these notes describe the current behavior only, without the history of earlier versions.

Project-specific notes live in a `CLAUDE.md` next to each project (loaded when you work in it). Before changing serializer behavior or the format, read `LsMsgPackCore/CLAUDE.md`: it has the rules both serializers share.

## Projects

| Folder | What |
|---|---|
| `LsMsgPackCore/` | `LsMsgPack.Core`: options, type resolving, schema, conversions, everything without `MsgPackItem`s; shared by both serializers |
| `LsMsgPackDebug/` | `LsMsgPackDebug`: the item-tree serializer (`MsgPackItem`, `Types/`), used by the explorers |
| `LsMsgPack/` | `LsMsgPack`: the fast serializer, same bytes without the item tree; streaming; `Http/` shared by the web formatters |
| `LsMsgPack.Data/` | `LsMsgPack.Data`: add-on for ADO.NET data readers (result sets and table dumps as streams, `MsgPackDataReader`, the row mapper); tests in `LsMsgPack.DataTests` |
| `LsMsgPack.Lz4/` | `LsMsgPack.Lz4`: LZ4 compression of the body (`MsgPackOptions.Compression = Lz4Compression.Block`) over K4os, MessagePack-CSharp's ext 98/99; the format is in Core `Compression/` |
| `LsMsgPack.SignalR/` | `LsMsgPack.SignalR`: SignalR hub protocol ("lsmsgpack", or "messagepack" with Microsoft's bytes), server and .NET client; tests in `LsMsgPack.SignalRTests`; TS side `clients/typescript/src/signalr.ts` |
| `LsMsgPackFormatters/`, `LsMsgPackWebApiFormatters/`, `LsMsgPackMvc/` | ASP.NET Core, Web API 2 + HttpClient, MVC 5 formatters (on LsMsgPack) |
| `LsMsgPack.Generator/` | source generator (contexts, generated readers/writers); its diagnostics are LSMP101-111 |
| `LsMsgPack.Analyzers/` (+ `.CodeFixes`) | analyzers LSMP001-012, packed into LsMsgPack.Core |
| `LsMsgPackFSharpTestTypes/` | F# types for the unit tests and the lsmsgpack-ts tests of the F# support (docs/FSharp.md) |
| `LsMsgPackUnityStubs/` | look-alikes of Unity's types in an assembly named `UnityEngine.CoreModule`, for the unit tests of the Unity rules (docs/Unity.md) |
| `LsMsgPackUnitySmokeTest/` | Unity itself (editor, Mono and IL2CPP players): a Unity project, not in the solution; needs Unity installed (see its CLAUDE.md) |
| `ObjectDebugger/` | rebuilds object trees from payloads without the types; validation; search |
| `LsMsgPack.Inspector/` | `InspectorDocument`: what the explorers show (tree, hex colors, property grid, issues, objects, search) as a model without a UI; used by the VS Code server and the cross-platform explorer |
| `MsgPackExplorer/`, `LsMsgPackFiddlerInspector/`, `LsMsgPackVisualStudioPlugin/` | Windows-only tools (old-style .NET Framework projects) |
| `MsgPackExplorer.Avalonia/` | MsgPack Explorer on Avalonia for any OS (on `LsMsgPack.Inspector`): the .NET tool `lsmsgpack-explorer` (package `LsMsgPack.Explorer`) |
| `LsMsgPackVsCode/` | VS Code extension "MsgPack Explorer" + `Server/` (LsMsgPackInspector) |
| `LsMsgPackRider/` | Rider plugin "MsgPack Explorer" (Kotlin/Swing, Gradle) over the same `LsMsgPackInspector`; not in the solution, not published yet |
| `LsMsgPackMcpServer/` | MCP server / CLI `lsmsgpack-mcp` |
| `LsMsgPackTypeScript/` | `lsmsgpack-ts`, TypeScript model generator |
| `clients/typescript/` | npm `@lsmsgpack/client` |
| `MicroFramework/` | own old copies of the sources, does not link the library files |

## Build and test

```bash
dotnet build LsMsgPack.slnf -c DEBUG                  # what CI does (.github/workflows/dotnet.yml), cross-platform projects only
dotnet test LsMsgPack.slnf --no-build -c DEBUG -m:1   # one project at a time (parallel runs were OOM-killed on 7 GB; the machine has 16 GB now)
dotnet test LsMsgPackUnitTests/LsMsgPackUnitTests.csproj -c Release --filter "TestCategory!=Benchmark"
dotnet test LsMsgPackInteropTests/LsMsgPackInteropTests.csproj -c Release
dotnet test LsMsgPack.DataTests -c Release --filter "TestCategory!=Benchmark"   # the data reader add-on (Dapper and SQLite as test dependencies)
dotnet test LsMsgPack.SignalRTests -c Release --filter "TestCategory!=Benchmark" # the hub protocol (Microsoft's MessagePack protocol and SignalR client as test dependencies)
cd LsMsgPackVsCode && npm install && npm test         # after dotnet build of LsMsgPackVsCode/Server
cd LsMsgPackRider && ./gradlew test                     # the Rider plugin (JAVA_HOME=<rider>/jbr, through limit.sh: see its CLAUDE.md)
dotnet test LsMsgPack.GeneratorTests
dotnet test LsMsgPack.AnalyzerTests
dotnet test LsMsgPackTypeScriptTests
cd clients/typescript && npm install && npm test        # live tests need dotnet build clients/typescript/test-server and LsMsgPackTypeScript
bash LsMsgPackAotSmokeTest/run.sh                       # NativeAOT with the generated code, then without it (LsMsgPackAotReflectionTest); clang, or gcc when clang is missing
bash LsMsgPackAotBenchmark/run.sh                       # speed under NativeAOT and the JIT, with and without the generated code (medians of 3 runs, ~5 minutes)
bash LsMsgPackUnitySmokeTest/run.sh                     # Unity 6 (~/Unity/Hub/Editor/<version>, UNITY=path to override): editor, Mono and IL2CPP players, ~7 minutes
```

- `-c DEBUG` only for the solution filter (the solution maps it to `Debug`): per project write `-c Debug`, since `-c DEBUG` builds into separate `bin/DEBUG` folders (Linux paths are case-sensitive) and `--no-build` then runs whatever old build is there.
- The test projects, the test server and the AOT smoke test target `net10.0`, so building them takes the .NET 10 SDK. The tools (`lsmsgpack-mcp`, `lsmsgpack-ts`, `LsMsgPackInspector`) stay `net8.0`: `RollForward=Major`, and `LatestMajor` where they load the user's assemblies (all of `lsmsgpack-ts`, the read-as worker of `lsmsgpack-mcp`).
- `LsMsgPack.sln` also has the Windows-only projects: they reference the library projects but cannot be built on Linux, mention it when a change could affect them (target frameworks, public API). They do not get transitive project references (they reference both `LsMsgPackDebug.csproj` and `LsMsgPack.Core.csproj`); the explorer, the VS plugin and the Fiddler inspector restore with `RestoreProjectStyle=PackageReference`, so the packages of the projects they reference (K4os.Compression.LZ4 of LsMsgPack.Lz4, System.Memory...) are copied to their output, and the `App.config` of MsgPackExplorer and LsMsgPackFiddlerInspector has hand-written binding redirects for System.Memory, System.Buffers, System.Numerics.Vectors and System.Runtime.CompilerServices.Unsafe: update them to the packages' assembly versions when those change (stale ones give a FileLoadException). LsMsgPackDebug and Core only load System.Memory where they need it (the schema cache; `FrameworkTypeInfo`'s `Memory<byte>` methods are `NoInlining` and only called for those types), so hosts without the redirects keep working.
- Configurations: `Debug` and `Release`. LsMsgPackDebug always keeps track (the explorers' build: items remember offsets and lengths, errors are `MpError` items of the item tree, which the serializer throws; `PreservePackages` keeps the item trees), see `LsMsgPackDebug/CLAUDE.md`.
- **No configuration mappings in project references** (`AdditionalProperties="Configuration=..."`): Visual Studio does not build references (`BuildProjectReferences=false`), so a reference to a configuration the solution build does not produce compiles against whatever is in that bin folder (an old build, members missing). To check a reference: delete the `bin/Debug` folders, build `-c Debug`, then again with `-p:BuildProjectReferences=false --no-restore`; or emulate the IDE with `dotnet msbuild <project> -t:Rebuild -p:BuildProjectReferences=false -p:BuildingInsideVisualStudio=true -p:CurrentSolutionConfigurationContents=<SolutionConfiguration>...`.

## Language and targets

- LsMsgPackDebug targets `netstandard2.0;netstandard2.1`, LsMsgPack.Core and LsMsgPack also `net8.0` (trim/AOT analyzers, `IsAotCompatible` on that target only). 2.1 exists for `RuntimeFeature.IsDynamicCodeSupported` (`PropertyAccessor.CanCompile`: not `IsDynamicCodeCompiled`, which is false on WebAssembly, where typed delegates are still 3-4.7x faster than reflection) and span APIs: write `#if NETSTANDARD2_1_OR_GREATER || NET5_0_OR_GREATER` (net8.0 does not define the NETSTANDARD symbols). .NET Framework picks 2.0, .NET 6/7 2.1, .NET 8+ net8.0, so the test projects (net10.0) run the net8.0 builds on .NET 10; the .NET Standard builds are only compiled. System.Memory and Unsafe are package references of the .NET Standard builds only.
- netstandard2.0 compiles as **C# 7.3**: no `??=`, switch expressions, `is not`, ranges, `using` declarations or nullable annotations. `Dictionary.TryAdd` comes from `Meta/MissingExtensions.cs`.
- Style: 2-space indentation, `_camelCase` fields, explicit types rather than `var`, comments explain why. `for` loops rather than `foreach` (except over an IEnumerable of unknown length, a Dictionary/HashSet, an iterator), backwards when the order cannot change the result, but never over span copies (slower backwards). Some files use a different brace style, match the file. Most files are UTF-8 with BOM, keep it when editing with scripts (Python `encoding='utf-8-sig'`).
- **Culture-sensitive string APIs are slow on Linux** (ICU): always pass `StringComparison.Ordinal` (`EndsWith`, `StartsWith`, `IndexOf(string)`, `Compare`).

## Packaging and docs

- The version comes from `CommonAssemblyInfo.cs` (read by `Packaging.props`). The npm client uses it as `yyyy.M.(d*100+build)`. Never edit versions by hand: `node scripts/set-version.mjs [version]` sets all of them (also the Visual Studio plugin, the MCP server's `server.json` and the VS Code extension with its changelog).
- **Before every release the numbers of `docs/Comparison.md` and the related docs are rerun: finish that by running `node scripts/set-version.mjs` once**, and say which versions it set. When it warns that the VS Code extension's `CHANGELOG.md` has no `## Unreleased` section, write the section of the new version from the changes since the last one.
- Releases are published by TeamCity (started by the maintainer), from `master`, with the version that is in git: it must be committed first.
- Each packable project has a `README.md` next to its project file, packed as the package's page on nuget.org: absolute links, no mermaid. Keep their examples in sync with `docs/` when the public API changes (see `docs/CLAUDE.md`).

## Performance

- **Keep the output stable.** Performance changes must not change the bytes or the round trip results: verify with the `lsmsgpack-perf` skill (A/B equivalence and benchmark against master), which also covers profiling with `perf`.
- The baseline is **System.Text.Json** (default options, as ASP.NET Core uses it). Numbers per library are in their CLAUDE.md.

## Working with the maintainer

- Create branches from `origin/master` with `--no-track` (`git switch --no-track -c <branch> origin/master`), then check `git status -sb` shows no upstream. With a tracking branch the maintainer's push landed on master.
- Commit, push and open pull requests only when asked. Commit messages: a short subject, a wrapped body explaining what and why, then the attribution line the harness provides.
- Report measured numbers (A/B, same session) and state behavior changes explicitly, the maintainer decides on format and behavior changes.
