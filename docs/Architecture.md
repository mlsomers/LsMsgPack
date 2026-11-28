# Source documentation and architecture

## Modules

| Project (folder) | Assembly / package | What it is |
|---|---|---|
| `LsMsgPackCore` | `LsMsgPack.Core` | What both serializers share and what doesn't depend on MsgPack items: the format settings (`MsgPackOptions`), media types, the indexed schema and its `SchemaStore`, property metadata and accessors, type resolvers, attributes and filters. |
| `LsMsgPackDebug` | `LsMsgPackDebug` | The original serializer and parser. It turns objects into a tree of MsgPack items (`MsgPackItem`, `Types/`) and that tree into bytes, and back. Built with `KEEPTRACK` (the `DebugKeepTrack` / `ReleaseKeepTrack` configurations), the items remember their offsets and lengths and errors become items instead of exceptions, which is what the explorer tools use. |
| `LsMsgPack` | `LsMsgPack` | The fast serializer. It writes the same bytes and reads the same values as LsMsgPackDebug with the same settings, without the item tree (typed writers and readers per type). Also has the options for other libraries (`LsMsgPackPresets`) and what the web formatters share (`Http/`). |
| `LsMsgPackFormatters` | `LsMsgPack.AspNetCore` | Input and output formatters for ASP.NET Core, see [WebFormatters.md](WebFormatters.md). |
| `LsMsgPackWebApiFormatters` | `LsMsgPack.AspNet.WebApi` | `MediaTypeFormatter` for ASP.NET Web API 2 and `HttpClient`, and the client side of the schema negotiation (`LsMsgPackSchemaHandler`). |
| `LsMsgPackMvc` | `LsMsgPack.AspNet.Mvc` | Model binder and action result for ASP.NET MVC 5 (.NET Framework 4.5 through 4.8). |
| `LsMsgPack.SignalR` | `LsMsgPack.SignalR` | A SignalR hub protocol on LsMsgPack for the server and the .NET client ("lsmsgpack", or "messagepack" with the bytes of Microsoft's protocol), see [SignalR.md](SignalR.md). |
| `MsgPackExplorer` | `MsgPackExplorer.exe` | The WinForms debugging tool (Windows, .NET Framework). The `MsgPackExplorer` UserControl can be used in other tools, like the two below. |
| `MsgPackExplorer.Avalonia` | `LsMsgPack.Explorer` (.NET tool `lsmsgpack-explorer`) | MsgPack Explorer on Avalonia for Linux, macOS and Windows (files, clipboard, objects, search), on `LsMsgPack.Inspector`. See its [README](../MsgPackExplorer.Avalonia/README.md). |
| `LsMsgPackFiddlerInspector` | `LsMsgPackFiddlerInspector.dll` | A tiny wrapper that makes MsgPack Explorer a Fiddler Inspector. |
| `LsMsgPackVisualStudioPlugin` | Visual Studio extension | MsgPack Explorer as a debugger visualizer for `byte[]`, `List<byte>`, streams and more. |
| `ObjectDebugger` | `ObjectDebugger.dll` | Rebuilds the objects of a payload without their types (type and property names from the indexed schema), and the search of the explorers. Used by MsgPack Explorer and the VS Code extension. |
| `LsMsgPack.Inspector` | `LsMsgPack.Inspector.dll` (not packed) | `InspectorDocument`: what the explorers show (tree, offsets, hex colors, property grid, validation, objects, search) as a model without a UI, read with LsMsgPackDebug (KEEPTRACK) and ObjectDebugger. |
| `LsMsgPackVsCode` | VS Code extension | MsgPack Explorer for VS Code (TypeScript webview), for values of the debugged program and `.msgpack` files. `Server/` (`LsMsgPackInspector`, net8.0) answers the webview's requests with `LsMsgPack.Inspector`. See its [README](../LsMsgPackVsCode/README.md). |
| `LsMsgPackMcpServer` | `LsMsgPackMcp` (.NET tool `lsmsgpack-mcp`) | MsgPack for AI agents: an MCP server and command line tool that decode payloads into text (with ObjectDebugger), and read bytes from the debugger of VS Code or Visual Studio through their extensions. See [Mcp.md](Mcp.md). |
| `MicroFramework` | | An old copy of the sources for the .NET Micro Framework. It doesn't link the current library files. |

Tests:
- `LsMsgPackUnitTests` (`LsMsgPackUnitTests`): most test classes run against both serializers (a `Debug...` subclass for LsMsgPackDebug and an `Ls...` subclass for LsMsgPack each), `CrossLibraryTests` checks that they write the same bytes in all settings, and `BenchmarkInvoices` compares them with System.Text.Json.
- `LsMsgPackInteropTests`: what MessagePack-CSharp and Nerdbank.MessagePack read of our output and the other way around, the source of [Compatibility.md](Compatibility.md); `BenchmarkLibraries` compares the speed with them, the source of [Comparison.md](Comparison.md).
- `LsMsgPackFormattersTests`, `LsMsgPackWebApiFormattersTests`, `LsMsgPackMvcTests`: the web formatters, in process.
- `LsMsgPack.SignalRTests`: the hub protocol against Microsoft's MessagePack protocol (the same bytes as "messagepack") and live hubs with the .NET clients on a TestServer.
- `LsMsgPackVsCode/test`: the VS Code extension (`npm test`): reading bytes from debuggers, text formats, and the inspector process.

`LsMsgPack.slnf` contains the projects that build on any platform (what CI builds). `LsMsgPack.sln` also has the Windows-only projects (the explorer, the Fiddler inspector and the Visual Studio plugin).

## How it works

**LsMsgPackDebug** works in two phases. Writing: object → tree of `MsgPackItem`s → bytes (each item writes itself). Reading: bytes → tree of `MsgPackItem`s → plain values (`object[]` for arrays, key/value pairs for maps) → objects. The item tree is what makes it useful for inspecting data, and also what makes it slower.

**LsMsgPack** skips the tree. Per type it builds a plan once (which properties, in which order, with typed getters and setters) and writes the values straight into a buffer, or reads them straight into the objects. Once a type has been written 1000 times (`LsMsgPackOptions.CompileWritersAfter`), its writer is compiled at runtime into straight-line code per property, and once it has been read 1000 times (`CompileReadersAfter`) so is its reader: the code the [source generator](SourceGenerator.md) writes at compile time (not under NativeAOT or on WebAssembly, where the runtime can't compile code). When a value isn't what it expects, it falls back to reading it the way LsMsgPackDebug does, so both return the same values.

Both use the decisions in `LsMsgPack.Core`: which properties are written (filters, property order), when a type id is needed and how it's resolved, and the indexed schema. See [schema.md](schema.md) for the wire formats.

### Startup time

The first call for a type does the one-time work: the plans are built and the JIT compiles the code they run. In a fresh process (.NET 8, one invoice of the [benchmark](Comparison.md) model) the first `Serialize` takes about 50 ms and the first `Deserialize` about 45 ms with the indexed schema (the default) or about 20 ms with property names; System.Text.Json takes about 70 ms and 10 ms. Most of it is JIT. Reading also resolves the type names of the schema and of type ids: your own classes are found in the assemblies the type you deserialize reaches, the names of framework types (a collection as a type id, say) in the public types of the framework, which an `LsMsgPackSerializer` starts loading on the thread pool when it is created (once per process). Create the serializer once, e.g. at startup or as a singleton.

For a command line tool, a serverless function or an app that should start quickly, publish it with ReadyToRun, which compiles the code ahead of time, the NuGet packages included:

```xml
<PropertyGroup>
  <PublishReadyToRun>true</PublishReadyToRun>
</PropertyGroup>
```

It needs a runtime identifier (`dotnet publish -r linux-x64`, `win-x64`...). Measured the same way, the first `Serialize` then takes about 25 ms and the first `Deserialize` about 20 ms with the schema or about 13 ms with property names; the code reaches full speed as before (the JIT still optimizes it once it runs often). Under NativeAOT nothing is compiled at runtime (see the [source generator](SourceGenerator.md)).

## Object model (LsMsgPackDebug)

![Hierarchy](https://github.com/mlsomers/LsMsgPack/blob/master/Hierarchy.png)

Each class can serialize and deserialize the associated MsgPack type. Types that have a variable length inherit from `MsgPackVarLen`.

## Worker classes (or services)

![Services](https://github.com/mlsomers/LsMsgPack/blob/master/Services.png)

`MsgPackSerializer` and `MsgPackSettings` are the classes end users are supposed to use (the entry points). For LsMsgPack (the fast serializer) these are `LsMsgPackSerializer` and `LsMsgPackOptions`; both options classes derive from `MsgPackOptions` in LsMsgPack.Core.

The diagrams are the class diagrams in `LsMsgPackDebug/Architecture/`.
