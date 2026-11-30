# LsMsgPack

LsMsgPack is the MessagePack (MsgPack) serializer to use: a fast serializer for .NET classes, used like the xml and json serializers. It writes and reads your objects directly, without an intermediate item tree. On the invoices of the benchmark it writes and reads about 5-6.5x as fast as System.Text.Json, with 35-47% smaller payloads.

To look inside MsgPack data (an item tree, validation), use [LsMsgPackDebug](https://www.nuget.org/packages/LsMsgPackDebug) instead.

- **Indexed schema** (on by default): each message lists its types and property names once, and the body refers to them by index. Messages are smaller, and data written by older or newer versions of your classes still loads.
- **Polymorphism** out of the box: a type id is written where a value's type differs from the declared type (a `List<IShape>` holding circles and squares), without extra attributes.
- **Fields** are serialized when they opt in (`[DataMember]`, `[JsonInclude]`...), or all public ones with a setting, after the properties: [schema.md](https://github.com/mlsomers/LsMsgPack/blob/master/docs/schema.md#fields).
- **Presets** for exchanging data with MessagePack-CSharp, Nerdbank.MessagePack and non-.NET libraries (Python, JavaScript...).
- Writes and reads exactly the same data as the [LsMsgPackDebug](https://www.nuget.org/packages/LsMsgPackDebug) serializer with the same settings.
- Targets .NET Standard 2.0 and 2.1: .NET Framework 4.6.2+, .NET, MAUI, Avalonia...

## Usage

```csharp
using LsMsgPack;

// Create one serializer per set of options and keep it: it's thread-safe and builds its plans per type once
LsMsgPackSerializer serializer = new LsMsgPackSerializer(); // or LsMsgPackSerializer.Default

byte[] data = serializer.Serialize(order);
Order copy = serializer.Deserialize<Order>(data);
```

There are also overloads that write to a `Stream` or an `IBufferWriter<byte>` (a `PipeWriter`, or an `ArrayBufferWriter<byte>` you reuse: no allocation per message), and read from a `Stream`, a `ReadOnlyMemory<byte>` or a `ReadOnlySequence<byte>` (in place when the data is in one array, otherwise from a pooled copy). For streams that must not be used synchronously (a network stream, an ASP.NET Core request or response body, a file opened for asynchronous I/O) there are `SerializeAsync`, `DeserializeAsync` and `PopulateAsync`. Reading from a stream takes one value and no byte more, so the stream is left right after it: values that follow one another on a connection are read one call at a time. There is no `ReadOnlySpan<byte>` overload: the reader works on arrays, so it would always copy. Pass the `ReadOnlyMemory<byte>` your span comes from (`array.AsMemory(offset, count)`, `memory.Slice(...)`), which is read in place.

To write and read many values one after another (database rows, several result sets or tables in one file), including arrays and maps whose length isn't known when they start and tables of objects with their schema written once, use `MsgPackStreamWriter` and `MsgPackStreamReader` (namespace `LsMsgPack.Streaming`), synchronously or asynchronously (`ReadElementsAsync<T>()` for the rows of a table as they arrive). See [streaming](https://github.com/mlsomers/LsMsgPack/blob/master/docs/Streaming.md). For ADO.NET data readers (result sets and table dumps without a class, dumps read back as a `DbDataReader`) there is the add-on [LsMsgPack.Data](https://www.nuget.org/packages/LsMsgPack.Data).

## Settings

Pass an `LsMsgPackOptions` to the constructor (the options are copied):

```csharp
using LsMsgPack;

LsMsgPackSerializer serializer = new LsMsgPackSerializer(new LsMsgPackOptions
{
  UseIndexedSchema = false,
  ObjectLayout = ObjectLayout.Map
});
```

To exchange data with other MsgPack libraries, start from a preset:

```csharp
LsMsgPackSerializer serializer = new LsMsgPackSerializer(LsMsgPackPresets.MessagePackCSharp()); // or Nerdbank(), Generic()
```

The [configurator](http://infotopie.nl/LsMsgPack/configurator.html) shows what each option costs and gives (payload size and speed against JSON, what is written) and writes the options for your choice.

## Source generator (NativeAOT, Blazor, trimming)

The package includes a source generator that writes the plans of your classes at compile time: it works where code can't be generated at runtime (NativeAOT, WebAssembly AOT, iOS), keeps your classes when trimming, and is faster (on WebAssembly AOT 7-8x writing, 3x reading). The data stays the same.

```csharp
[LsMsgPackSerializable(typeof(Order))]
public partial class AppMsgPackContext : LsMsgPackContext { }
```

Create the serializer with it: `new LsMsgPackSerializer(AppMsgPackContext.Default, options)`. For trimmed and NativeAOT apps that's the constructor without trim or AOT warnings: the ones without a context are marked `[RequiresUnreferencedCode]` and `[RequiresDynamicCode]`. With C# 9 or later the context is also registered when the assembly loads, so serializers created without it use it too. To use the classes you already marked, without a context class: `<LsMsgPackGenerate>Serializable;DataContract;JsonSerializable</LsMsgPackGenerate>` in the project file. See [the source generator](https://github.com/mlsomers/LsMsgPack/blob/master/docs/SourceGenerator.md).

## Reading data you don't trust

Type ids let the data pick the classes that are created. The serializer only creates types assignable to the declared type. To restrict them further, set a type guard:

```csharp
using LsMsgPack.TypeResolving.Types;

LsMsgPackOptions options = new LsMsgPackOptions();
options.TypeGuard = new AllowedTypesGuard().AllowAssemblyOf(typeof(IShape));
```

## Documentation

- [Client applications](https://github.com/mlsomers/LsMsgPack/blob/master/docs/ClientApps.md): files, web services, trimming
- [The source generator](https://github.com/mlsomers/LsMsgPack/blob/master/docs/SourceGenerator.md): NativeAOT, WebAssembly AOT, trimming, speed
- [Wire formats, the indexed schema and polymorphism](https://github.com/mlsomers/LsMsgPack/blob/master/docs/schema.md)
- [Compatibility with other MsgPack libraries](https://github.com/mlsomers/LsMsgPack/blob/master/docs/Compatibility.md)
- [LsMsgPack vs MessagePack-CSharp vs Nerdbank.MessagePack](https://github.com/mlsomers/LsMsgPack/blob/master/docs/Comparison.md): benchmarks, and when to pick which
- [Configurator](http://infotopie.nl/LsMsgPack/configurator.html): the options with their cost and gain, and the code; [savings calculator](http://infotopie.nl/LsMsgPack/cloud-savings.html): what the smaller payloads save in cloud traffic
- [Security](https://github.com/mlsomers/LsMsgPack/blob/master/docs/security.md)
- [Streaming](https://github.com/mlsomers/LsMsgPack/blob/master/docs/Streaming.md): `MsgPackStreamWriter` and `MsgPackStreamReader`, values one after another, arrays and maps of unknown length, an index at the end of the stream to go to any table or row
- [Converters](https://github.com/mlsomers/LsMsgPack/blob/master/docs/Converters.md): write a type as another type (value objects, types of other libraries, other formats for built-in types)
- [Enums](https://github.com/mlsomers/LsMsgPack/blob/master/docs/Enums.md): by number (the default) or by name (`EnumFormat.Name`, `[MsgPackEnumFormat]`, or the string enum attributes of System.Text.Json, Json.NET, MessagePack-CSharp and MsgPack.Cli); readers take both
- [Unity](https://github.com/mlsomers/LsMsgPack/blob/master/docs/Unity.md): Unity 6 in the editor and in Mono and IL2CPP players, Unity's structs, `[SerializeField]`, the generator in Unity, stripping
- [F# types](https://github.com/mlsomers/LsMsgPack/blob/master/docs/FSharp.md): records, options (as their values), unions (a case as an object with its name as the type id, fieldless cases as their names), lists, sets and maps, without setup
- [Naming policies](https://github.com/mlsomers/LsMsgPack/blob/master/docs/NamingPolicies.md): camelCase, snake_case or kebab-case names for readers in other languages (`PropertyNamingPolicy`, `DictionaryKeyPolicy`, `EnumNamingPolicy`, the same names as System.Text.Json's policies)
- [Reporting differences](https://github.com/mlsomers/LsMsgPack/blob/master/docs/ReadDifferences.md): what didn't match between the data and your classes (`serializer.Deserialize<T>(data, out ReadDifferences differences)`, or a callback for the async methods)
- [Extension data](https://github.com/mlsomers/LsMsgPack/blob/master/docs/ExtensionData.md): keep the members of the data a class doesn't have and write them again (`MsgPackExtensionData`, `[JsonExtensionData]`)
- [Serialization callbacks](https://github.com/mlsomers/LsMsgPack/blob/master/docs/Callbacks.md): run code before and after an object is written or read, e.g. to validate it (`IMsgPackOnDeserialized`..., System.Text.Json's `IJsonOnDeserialized`...)
- [Reading into existing instances](https://github.com/mlsomers/LsMsgPack/blob/master/docs/Populate.md): `Populate(bytes, target)` fills an object you have, `MsgPackOptions.Populate` and `[MsgPackPopulate]` read into what members without a setter (or settable ones) hold
- [Shared objects and cycles](https://github.com/mlsomers/LsMsgPack/blob/master/docs/References.md): an object referenced twice or a cycle is written once and read back as the same instance (`ReferenceHandling.Preserve`)
- ASP.NET formatters built on LsMsgPack: [LsMsgPack.AspNetCore](https://www.nuget.org/packages/LsMsgPack.AspNetCore), [LsMsgPack.AspNet.WebApi](https://www.nuget.org/packages/LsMsgPack.AspNet.WebApi), [LsMsgPack.AspNet.Mvc](https://www.nuget.org/packages/LsMsgPack.AspNet.Mvc)
- SignalR hub protocol: [LsMsgPack.SignalR](https://www.nuget.org/packages/LsMsgPack.SignalR)
- LZ4 compression of the body in MessagePack-CSharp's format (`Compression = Lz4Compression.Block`): [LsMsgPack.Lz4](https://www.nuget.org/packages/LsMsgPack.Lz4), see [compression](https://github.com/mlsomers/LsMsgPack/blob/master/docs/Compression.md)
- Source, issues and MsgPack Explorer (a tool to look inside MsgPack data): [github.com/mlsomers/LsMsgPack](https://github.com/mlsomers/LsMsgPack)
