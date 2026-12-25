# Compatibility with other MsgPack libraries

MsgPack standardizes the value types (integers, strings, binary data, arrays, maps, extensions), their bytes and one extension: the timestamp. How a .NET class, a `Guid` or a `decimal` is written is up to each library (see the proposal [msgpack/msgpack#334](https://github.com/msgpack/msgpack/pull/334)). So every library can read LsMsgPack's bytes, but whether it gets the objects back depends on the settings below.

*Tested* means checked by the `LsMsgPackInteropTests` project (MessagePack-CSharp 4.1.2 and Nerdbank.MessagePack 1.4.108, with the invoice model of the benchmark), or by hand for Python (msgpack 1.2.2) and JavaScript (@msgpack/msgpack 3.1.3).

| Library | LsMsgPackDebug writes, the library reads | The library writes, LsMsgPackDebug reads |
|---|---|---|
| [MessagePack-CSharp](#messagepack-csharp) | `WithContractless()`, `DotNetOptimizedGuidFormatter` and a formatter for LsMsgPack's decimal | maps (contractless) |
| [Nerdbank.MessagePack](#nerdbankmessagepack) | decimal extension type code 1 | two extensions registered in LsMsgPackDebug (Guid and decimal) |
| [Python, JavaScript](#python-and-javascript) | decode Guids and decimals (snippets below) | Guids as bytes in .NET order, decimals as strings |
| [Other libraries](#other-libraries-not-tested) | maps keyed by property names | maps keyed by property names |

LsMsgPackDebug always needs `UseIndexedSchema = false`, and for writing `ObjectLayout = ObjectLayout.Map` (objects are arrays by default) and `DateTimeFormat = DateTimeFormat.Timestamp` (DateTimes are LsMsgPack's extension type 6 by default), see below.

LsMsgPack (`LsMsgPackSerializer`) writes the same bytes as LsMsgPackDebug with the same settings and reads the same data, so everything here applies to it too (the interop tests run against both) (custom extensions are `LsExtension<T>` there, with the same bytes as LsMsgPackDebug's `ICustomExt` for the same type code).

## LsMsgPack presets

LsMsgPack has ready-made options that match the **default settings** of other libraries (`LsMsgPackPresets`, every call returns new options). The other side only has to read and write objects as maps keyed by property names (MessagePack-CSharp: the contractless resolver or `[MessagePackObject(true)]`), nothing else needs configuring there. Tested by `PresetTests` in `LsMsgPackInteropTests`.

| Preset | Writes | Tested |
|---|---|---|
| `LsMsgPackPresets.MessagePackCSharp()` | names, every value, no type ids, public fields (after the properties), Guid and decimal as strings, `DateTime` as a timestamp (`DateTimeKind.Unspecified` taken as UTC), `DateTimeOffset` as `[clock time, offset in minutes]` (the offset is kept), `BigInteger`, `Int128` and `UInt128` as bin (little-endian) | the same bytes as `MessagePackFormatterFactory.Default.WithContractless()` for the 100 invoices, a class with `DateTimeOffset`, `Guid`, `decimal`, and one with big integers; a class with public fields (`PresetFieldTests`); both directions |
| `LsMsgPackPresets.Nerdbank()` | names, every value, no type ids, public fields (after the properties), decimal as extension type 4, reads Nerdbank's Guid (extension type 2); Guids are written as bin 16, which Nerdbank reads. `DateTime` as a timestamp, `DateTimeOffset` is LsMsgPack's default, the same as Nerdbank's | the invoices and a class with public fields with a default `MessagePackSerializer`, both directions |
| `LsMsgPackPresets.Generic()` | Python, JavaScript, Go, Rust...: names, every value, no type ids, only the fields that opt in (`[DataMember]`, `[JsonInclude]`...), Guid and decimal as strings, dates as timestamps (also `DateTimeOffset`, the offset is lost) | the values as MessagePack-CSharp reads them untyped |
| `LsMsgPackPresets.LsMsgPack()` | LsMsgPack's defaults (the indexed schema, `DateTime` as extension type 6) | `CrossLibraryTests` |

```csharp
using LsMsgPack;

LsMsgPackSerializer serializer = new LsMsgPackSerializer(LsMsgPackPresets.MessagePackCSharp());
byte[] bytes = serializer.Serialize(invoice); // read by MessagePackSerializer.Deserialize<Invoice>(bytes, options) with MessagePackFormatterFactory.Default.WithContractless()
```

The presets set these options of LsMsgPack (its defaults are what `LsMsgPackPresets.LsMsgPack()` writes; `UnspecifiedDateTimeKind` is shared with LsMsgPackDebug):

- `GuidFormat`: `Binary` (bin 16, default) or `String` (36 characters, "D" format; reading then accepts both).
- `DecimalFormat`: `Extension` (the decimal extension, default) or `String` (invariant culture, also when a decimal extension is registered; strings are always read).
- `DateTimeOffsetFormat` (Core, shared with LsMsgPackDebug): `TimestampAndOffset` (`[the moment as a timestamp, the offset in minutes]`, default, Nerdbank's bytes), `Timestamp` (the moment, the offset is lost) or `ClockTimeAndOffset` (MessagePack-CSharp's array). Reading takes a timestamp in any format; the two arrays look the same, so the array is read as the option says.
- `BigIntegerFormat`: `Extension` (an integer when the value fits in 64 bits, otherwise extension type -2, default) or `Binary` (MessagePack-CSharp's bin; reading accepts every format).
- `DateTimeFormat` (Core, shared with LsMsgPackDebug): `Native` (default, extension type 6 with the ticks and the Kind) or `Timestamp` (the timestamp of the spec, set by every preset for another library). Reading takes both.
- `UnspecifiedDateTimeKind`: `Utc` (default, as MessagePack-CSharp) or `Local`, for timestamps. For reading see `DateTime` in [LsMsgPackDebug settings](#lsmsgpackdebug-settings).
- `LsMsgPack.Extensions.NerdbankGuidExtension`: reads Nerdbank's Guid (extension type 2, big-endian).

The web formatters use `Generic()` for the plain media types by default, set another preset with `AddLsMsgPackSerializerFormatters(o => o.Plain = LsMsgPackPresets.MessagePackCSharp())`, see [WebFormatters.md](WebFormatters.md).

## LsMsgPackDebug settings

```csharp
using LsMsgPack;
using LsMsgPackDebug;
using LsMsgPack.TypeResolving.Interfaces;

MsgPackSettings compatible = new MsgPackSettings()
{
  UseIndexedSchema = false, // required: the indexed schema is LsMsgPack's own format
  ObjectLayout = ObjectLayout.Map, // required for writing: objects as maps keyed by property names
  DateTimeFormat = DateTimeFormat.Timestamp, // required for writing: DateTimes as timestamps, which other libraries read as dates
  DynamicFilters = new IMsgPackPropertyIncludeDynamically[0], // optional: also write null, "", 0 and false
  AddTypeIdOptions = AddTypeIdOption.Never // optional: no type ids, only when nothing is polymorphic
};

byte[] bytes = MsgPackSerializer.Serialize(invoice, compatible);
Invoice read = MsgPackSerializer.Deserialize<Invoice>(bytes, compatible);
```

`MsgPackSettings.Default_UseIndexedSchema = false`, `MsgPackSettings.Default_ObjectLayout = ObjectLayout.Map` and `MsgPackSettings.Default_DateTimeFormat = DateTimeFormat.Timestamp` change the defaults of all new settings. `MsgPackMediaTypes.ToPlain(settings)` makes a copy with the indexed schema off, objects as maps, no type ids and DateTimes as timestamps.

- **`UseIndexedSchema = false`** (required, for reading and writing). With the indexed schema (the default) LsMsgPackDebug writes two objects: a map of type names with their property names, then the object, with the positions of those names as keys. Other libraries read one object, the schema: MessagePack-CSharp fails to read it as a class but reads it as `object` without an error (the rest is ignored), Python's `unpackb` and JavaScript's `decode` fail with "extra data". Without the schema an object is a map keyed by its property names, the most common layout. LsMsgPackDebug with the schema also expects the schema when reading, so data from other libraries needs this setting too.
- **`ObjectLayout = ObjectLayout.Map`** (required for writing). By default LsMsgPackDebug writes an object as an array of its values (`ObjectLayout.Array`), which a reader can only map onto properties when it knows their order. Other libraries read objects from maps keyed by property names, except MessagePack-CSharp's integer keys (see below). Reading does not need it: LsMsgPackDebug reads objects from maps and arrays.
- **Schema references** (`WriteSchemaReference` with a `SchemaStore`). Instead of the schema, the data then starts with a reference to it: an extension (fixext16, type 2) holding the first 16 bytes of the SHA-256 hash of the schema. Only LsMsgPackDebug readers that hold the schema in their `SchemaStore` can read it, other libraries read the extension and stop. Not tested with other libraries, it needs the indexed schema anyway.
- **Default values** (`DynamicFilters`). By default LsMsgPackDebug leaves out values that equal the default of their type (`FilterDefaultValues`): null, 0, `false`, `Guid.Empty` and so on. An empty string is written, like the JSON serializers do (the default of a string is null; `new FilterDefaultValues(omitEmptyStrings: true)` leaves it out too). A reader keeps what the constructor set for a missing value, so a class with other initial values does not round trip: `public int Retries { get; set; } = 3;` written as 0 is read as 3 (by LsMsgPackDebug too). The other libraries write every value. Without the filter LsMsgPackDebug writes them all, and then writes the same bytes as MessagePack-CSharp for a class of strings, numbers and booleans (tested). Leaving them out is safe when the classes of all readers start with the default values of the types.
- **Type ids** (`AddTypeIdOptions`). LsMsgPackDebug adds a type id when a value's type differs from the declared type: an extra key `""` in an object's map, or a map `{ "": "DateTime", "@": value }` around other values (e.g. a `DateTime` in a property of type `object`). Other libraries skip the `""` key of an object, but read a wrapped value as a map. `AddTypeIdOption.Never` writes only the value (tested), then LsMsgPackDebug can no longer restore the types of polymorphic members.
- **`DateTimeOffset`** (`DateTimeOffsetFormat`): by default `[the moment as a timestamp, the offset in minutes]`, the offset is kept (as JSON keeps it). Nerdbank.MessagePack writes and reads the same bytes. MessagePack-CSharp writes an array of the same shape with the clock time in the timestamp, so each reads the other's array as another moment (off by the offset): use `ClockTimeAndOffset` with it. `Timestamp` writes the moment only (the offset is lost), which every library reads as a date.
- **`DateTimeFormat = DateTimeFormat.Timestamp`** (required for writing). By default (`Native`) a `DateTime` is extension type 6 (fixext 8) holding `DateTime.ToBinary()`: the ticks and the Kind, so it reads back as it was written (a `Local` value as the same moment in the reader's local time, as Json.NET and System.Text.Json read a time with an offset). Other libraries read it as an unknown extension, not as a date. Reading takes both formats, whatever the option says.
- **`DateTime`** as a timestamp: a timestamp is a moment in UTC, it does not keep the `DateTimeKind`. LsMsgPackDebug writes an `Unspecified` value as the same clock time in UTC (`UnspecifiedDateTimeKind = Utc`, the default, as JSON writes it without an offset), as MessagePack-CSharp does; Nerdbank.MessagePack refuses it. All three read timestamps as UTC (`ReadDateTimeKind = Utc`, LsMsgPack's default): `Utc` and `Unspecified` values keep their clock time in any time zone, as System.Text.Json reads them (the Kind of an `Unspecified` value becomes `Utc`), and a `Local` value comes back as the same moment in UTC (System.Text.Json: in local time). `ReadDateTimeKind = Unspecified` reads the UTC clock time as `Unspecified`. With both set to `Local` (or `MsgPackOptions.Default_UnspecifiedDateTimeKind` and `Default_ReadDateTimeKind`) an `Unspecified` value is taken as the writer's local time and every timestamp is read as local time, so an `Unspecified` midnight written in New York reads as 06:00 in Amsterdam.
- **Names** must match exactly (they are case-sensitive).

## How values are written

| .NET | LsMsgPackDebug | MessagePack-CSharp (default) | Result |
|---|---|---|---|
| integers, `float`, `double`, `bool`, `string`, `byte[]`, null | the formats of the spec, integers in the smallest one | the same bytes | tested |
| enums | their number (by name with `EnumFormat.Name` or an attribute, see [Enums.md](Enums.md)) | the same bytes (by name: `EnumAsStringFormatterFactory<T>` or `GenericEnumAsStringFormatterFactory`) | tested, also by name and Nerdbank's `SerializeEnumValuesByName` |
| arrays and lists, dictionaries | array, map | the same bytes | tested |
| a single `KeyValuePair<,>` (not in a collection) | array `[key, value]` | the same bytes | tested (LsMsgPackDebug's own bytes) |
| other collections of `KeyValuePair<,>` (`List<KeyValuePair<,>>`...) | map, like a dictionary (duplicate keys are kept) | array of `[key, value]` arrays (Nerdbank.MessagePack: array of maps `{ Key, Value }`) | incompatible (measured, not in the interop tests) |
| `DateTime` | extension type 6: `DateTime.ToBinary()` (`DateTimeFormat.Native`, the default), or with `DateTimeFormat.Timestamp` a timestamp (extension type -1) | a timestamp: the same bytes as `Timestamp` (except `Unspecified`, see above) | tested with `Timestamp`; MessagePack-CSharp reads the extension as an error |
| `char`, `TimeSpan`, `DateOnly`, `TimeOnly`, `Uri` | number, ticks, day number, ticks, string | the same bytes | tested |
| `Half`, `Version`, `StringBuilder`, `Rune`, `Complex` | float32, string, string, code point, `[real, imaginary]` | the same bytes | tested (Nerdbank: the same for `Half`, `Version`, `Rune`; `Complex` and `StringBuilder` are maps there) |
| `CultureInfo` | its name | not supported | Nerdbank: the same bytes (tested) |
| `nint`, `nuint` | integer | not supported | |
| `Memory<byte>`, `ReadOnlyMemory<byte>`, `ArraySegment<byte>` | bin | the same bytes | tested |
| tuples (`Tuple<...>`, `ValueTuple<...>`) | array of the items, the 8th item (the rest) is an array of its own | the same bytes | tested, also Nerdbank |
| multidimensional arrays | `[length0, length1, ..., [items]]` | the same bytes | tested (Nerdbank: nested arrays) |
| `BitArray`, immutable and frozen collections | array (of booleans), array or map | the same bytes | tested (`BitArray`, `ImmutableArray`, `ImmutableList`, `ImmutableDictionary`) |
| `BigInteger`, `Int128`, `UInt128` | integer when it fits in 64 bits, otherwise extension type -2 (big-endian two's complement, as short as possible) | bin, little-endian (always 16 bytes for `Int128`) | LsMsgPackDebug reads the bin, `BigIntegerFormat.Binary` (LsMsgPack) writes it. Nerdbank: integers too, beyond 64 bits its own extension types 3, 5 and 6 |
| `Guid` | bin 16 in the byte order of `Guid.ToByteArray()` | a string of 36 characters | LsMsgPackDebug reads the string, configure MessagePack-CSharp to read bin 16 (`DotNetOptimizedGuidFormatter` writes the same bytes as LsMsgPackDebug) |
| `decimal` | extension type 1: the 16 bytes of `System.Decimal` | a string (`"1234.50"`) | LsMsgPackDebug reads the string, MessagePack-CSharp needs a formatter for the extension |
| `DateTimeOffset` | `[the moment as a timestamp, the offset in minutes]` (Nerdbank's bytes) | `[the clock time as a timestamp, the offset in minutes]` | the same shape, another moment: `DateTimeOffsetFormat.ClockTimeAndOffset` writes MessagePack-CSharp's bytes (tested) |
| class | map keyed by property names (or the indexed schema), or with `ObjectLayout.Array` an array of the values | array (`[Key(0)]`), or map keyed by names (`[Key("Name")]`, contractless) | maps: tested. Arrays: the same bytes with `ObjectLayout.Array` in the order of the keys (see below), tested |
| polymorphic value | type id in the object's map (key `""`) | `[UnionTag]`: array of the union key and the object | incompatible |
| default values | left out | written | see above |

JSON document types (`JsonElement`, `JsonDocument`, `JsonNode`, Json.NET's `JObject`...) aren't supported: MsgPack has no form for them. Hold the JSON text in a `string`, or the values in a class of your own (analyzer [LSMP009](Analyzers.md#lsmp009-json-document-type-is-not-serialized)).

## MessagePack-CSharp

Tested with 4.1.2: all 100 invoices of the benchmark read back identical in both directions. The code below is for version 4. Version 3 has the same wire format under other names, see its [migration guide](https://github.com/Cysharp/MessagePack-CSharp/blob/master/doc/migrating_v3-v4.md).

**LsMsgPackDebug writes, MessagePack-CSharp reads.** Read objects as maps keyed by property names (`WithContractless()`, or `[MessagePackObject(keyAsPropertyName: true)]`), Guids as binary (`DotNetOptimizedGuidFormatter`) and add a formatter for LsMsgPack's decimal:

```csharp
using MessagePack;
using MessagePack.Formatters;

// Keep the options in a static field: the resolver holds the formatters
MessagePackSerializerOptions options = new MessagePackSerializerOptions(new MessagePackFormatterResolver(
  new LsMsgPackFormatterFactory(), MessagePackFormatterFactory.Default.WithContractless()));

Invoice invoice = MessagePackSerializer.Deserialize<Invoice>(bytes, options);
```

```csharp
public sealed partial class LsMsgPackFormatterFactory : MessagePackFormatterFactory
{
  public override object CreateFormatter<TWriteBuffer, TReadBuffer>(Type type)
  {
    if (type == typeof(Guid))
      return new DotNetOptimizedGuidFormatter<TWriteBuffer, TReadBuffer>();
    if (type == typeof(decimal))
      return new LsMsgPackDecimalFormatter<TWriteBuffer, TReadBuffer>();
    return null; // the next factory
  }
}

public sealed partial class LsMsgPackDecimalFormatter<TWriteBuffer, TReadBuffer> : IMessagePackFormatter<TWriteBuffer, TReadBuffer, decimal>
{
  public void Initialize(MessagePackFormatterResolver resolver) { }

  public void Serialize(ref TWriteBuffer buffer, ref SerializeState state, decimal value)
  {
    byte[] bytes = new byte[16];
    MemoryMarshal.Write(bytes, in value);
    buffer.WriteExtHeader(1, bytes.Length);
    buffer.WriteRaw(bytes);
  }

  public void Deserialize(ref TReadBuffer buffer, ref DeserializeState state, ref decimal value)
  {
    (sbyte typeCode, int length) = buffer.ReadExtHeader();
    if (typeCode != 1 || length != 16)
      throw new MessagePackSerializationException($"Expected an LsMsgPack decimal (extension type 1, 16 bytes) but found extension type {typeCode} ({length} bytes)");
    if (!buffer.TryGetSpan(length, out ReadOnlySpan<byte> bytes))
      throw new MessagePackSerializationException("The LsMsgPack decimal is truncated");
    value = MemoryMarshal.Read<decimal>(bytes);
    buffer.Advance(length);
  }
}
```

With these options MessagePack-CSharp also writes what LsMsgPackDebug reads.

**MessagePack-CSharp writes, LsMsgPackDebug reads.**

- Write objects as maps keyed by property names (contractless, `keyAsPropertyName: true`, or string keys equal to the property names), or use integer keys (arrays) with the settings below.
- Guids and decimals: LsMsgPackDebug reads the default strings.
- LZ4 compression (`WithLz4Block()` or `WithLz4BlockArray()` of the package MessagePack.LZ4, extension types 98 and 99): LsMsgPack reads both modes with `Compression = Lz4Compression.Block` (or `BlockArray`) of the package LsMsgPack.Lz4, and MessagePack-CSharp reads what it writes with either. See [Compression.md](Compression.md).
- Do not use the typeless serializer (extension type 100).

```csharp
byte[] bytes = MessagePackSerializer.Serialize(invoice, new MessagePackSerializerOptions(MessagePackFormatterFactory.Default.WithContractless()));
Invoice read = MsgPackSerializer.Deserialize<Invoice>(bytes, new MsgPackSettings() { UseIndexedSchema = false });
```

**Integer keys** (`[Key(0)]`, `[Key(1)]`... arrays): LsMsgPackDebug writes and reads the same bytes with `ObjectLayout.Array` when its `PropertyOrder` puts the properties in the order of the keys. With keys that follow the declaration order (0, 1, 2... without gaps, base class first) that is `PropertyOrder.Declaration`. LsMsgPackDebug does not read the `Key` attributes themselves, and does not write gaps (nil for missing keys).

```csharp
MsgPackSettings positional = new MsgPackSettings()
{
  UseIndexedSchema = false,
  DateTimeFormat = DateTimeFormat.Timestamp,
  ObjectLayout = ObjectLayout.Array,
  PropertyOrder = PropertyOrder.Declaration,
  AddTypeIdOptions = AddTypeIdOption.Never,
  DynamicFilters = new IMsgPackPropertyIncludeDynamically[0] // MessagePack-CSharp writes every value
};
```

A nil sets the property to null (the type's default for value types), as MessagePack-CSharp does. Only with `FilterDefaultValues` in the `DynamicFilters` (the default, not in these settings) does LsMsgPackDebug read a nil as the value of the property's `[DefaultValue]`, which is the value it left out. A value missing after the end of the array leaves the property as the constructor made it.

**Incompatible**: `[UnionTag]` and `DateTimeKind.Unspecified` (see the settings above). `DateTimeOffset` needs `DateTimeOffsetFormat.ClockTimeAndOffset`.

## Nerdbank.MessagePack

Nerdbank.MessagePack is the newer library of MessagePack-CSharp's maintainer. It writes objects as maps keyed by property names and writes every value, like LsMsgPackDebug with the settings above. Tested with 1.4.108: all 100 invoices read back identical in both directions. The differences:

- `Guid`: extension type 2 with the bytes in big-endian (RFC 4122) order. It also reads LsMsgPackDebug's bin 16.
- `decimal`: extension type 4 with the same 16 bytes as LsMsgPack's extension type 1. Its extension type 1 is an object reference.

**LsMsgPackDebug writes, Nerdbank reads.** Tell Nerdbank that decimals are extension type 1, and move its object references to a free type code:

```csharp
using Nerdbank.MessagePack;
using PolyType;

MessagePackSerializer serializer = new MessagePackSerializer()
{
  LibraryExtensionTypeCodes = LibraryReservedMessagePackExtensionTypeCode.Default with { Decimal = 1, ObjectReference = 10 }
};

Invoice invoice = serializer.Deserialize<Invoice, Shapes>(bytes);

[GenerateShapeFor<Invoice>]
partial class Shapes { }
```

Instead, LsMsgPackDebug can write decimals as extension type 4: set `MpDecimal.Default_TypeSpecifier = 4` when the application starts, before anything is serialized or deserialized. This applies to all settings, and LsMsgPackDebug then reads extension type 4 instead of 1.

**Nerdbank writes, LsMsgPackDebug reads.** Register an extension for Nerdbank's Guid, and a second decimal for extension type 4:

```csharp
using LsMsgPack;
using LsMsgPackDebug;
using LsMsgPackDebug.Types.Extensions;

MsgPackSettings fromNerdbank = new MsgPackSettings()
{
  UseIndexedSchema = false,
  ObjectLayout = ObjectLayout.Map,
  DateTimeFormat = DateTimeFormat.Timestamp, // also allows a custom extension of type 6 (Nerdbank's big integers)
  CustomExtensionTypes = new ICustomExt[]
  {
    new MpDecimal((MsgPackSettings)null), // extension type 1, used for writing
    new MpDecimal((MsgPackSettings)null) { TypeSpecifier = 4 }, // reads Nerdbank's decimal
    new NerdbankGuidExtension() // reads Nerdbank's Guid
  }
};

/// <summary>
/// Nerdbank.MessagePack's Guid: extension type 2 with the bytes in big-endian order (LsMsgPackDebug keeps writing bin 16)
/// </summary>
public class NerdbankGuidExtension : BaseCustomExt<NerdbankGuidExtension, Guid>
{
  public NerdbankGuidExtension() : base() { }

  public NerdbankGuidExtension(MsgPackSettings settings) : base(settings) { }

  protected override sbyte DefaultTypeSpecifier { get { return 2; } }

  public override Guid FromBytes(byte[] bytes)
  {
    return new Guid(bytes, bigEndian: true);
  }

  public override byte[] GetBytes(Guid item)
  {
    byte[] bytes = new byte[16];
    item.TryWriteBytes(bytes, bigEndian: true, out _);
    return bytes;
  }
}
```

Without the Guid extension LsMsgPackDebug throws a `MsgPackException` that names extension type 2.

Nerdbank's `PropertyNamingPolicy = MessagePackNamingPolicy.CamelCase` writes the same names as `PropertyNamingPolicy = MsgPackNamingPolicy.CamelCase` here (tested, see [NamingPolicies.md](NamingPolicies.md)).

**Incompatible**: unions (a two element array, or a map with the type as key), `[Key]` members (an array or a map with integer keys), `DateTimeKind.Unspecified`, which Nerdbank refuses by default, and big integers beyond 64 bits (Nerdbank's extension types 3, 5 and 6, LsMsgPackDebug's -2).

`DateTimeOffset` (LsMsgPack's default) and big integers that fit in 64 bits are the same bytes (tested).

## Python and JavaScript

Tested by hand with msgpack 1.2.2 (Python) and @msgpack/msgpack 3.1.3 (JavaScript), and LsMsgPackDebug with `UseIndexedSchema = false`, `ObjectLayout = ObjectLayout.Map` and `DateTimeFormat = DateTimeFormat.Timestamp`. These libraries have no classes: an object is a dict or a plain object keyed by property names.

**Reading LsMsgPackDebug's output:**

- Timestamps: `unpackb(data, timestamp=3)` returns a `datetime` in UTC, `decode` a `Date`.
- `Guid`: 16 bytes in .NET's byte order. In Python use `uuid.UUID(bytes_le=value)`, `bytes=` gives a different UUID.
- `decimal`: `ExtType(code=1, ...)` in Python and `ExtData { type: 1, ... }` in JavaScript, decode them with the functions below.
- An indexed schema payload fails in `unpackb` and `decode` ("extra data"). `Unpacker` and `decodeMulti` read both objects, but the keys are positions and nested objects do not say which type's names they use.

**Writing for LsMsgPackDebug:**

- A dict or object keyed by the property names. LsMsgPackDebug ignores keys it does not know.
- `Guid`: the 16 bytes in .NET's order: `uuid.bytes_le` in Python, `dotnetGuidBytes` below in JavaScript.
- `decimal`: a string (`"64764.60"`), LsMsgPackDebug parses it.
- `DateTime`: `packb(value, datetime=True)` with timezone-aware datetimes in Python, a `Date` in JavaScript.
- Enums: their number, or their name (LsMsgPack reads both).

```python
import msgpack, struct, uuid
from datetime import datetime, timezone
from decimal import Decimal

def dotnet_decimal(data):
    """LsMsgPack's decimal (extension type 1): flags (sign and scale), high 32 bits and low 64 bits, little-endian"""
    flags, hi, lo = struct.unpack('<iIQ', data)
    digits = tuple(int(d) for d in str((hi << 64) | lo))
    return Decimal((1 if flags < 0 else 0, digits, -((flags >> 16) & 0xFF)))

invoice = msgpack.unpackb(data, timestamp=3)
invoice_id = uuid.UUID(bytes_le=invoice['Id'])
subtotal = dotnet_decimal(invoice['SubTotal'].data)

data = msgpack.packb({'Id': invoice_id.bytes_le, 'SubTotal': '64764.60', 'InvoiceDate': datetime.now(timezone.utc)}, datetime=True)
```

```javascript
import { decode, encode } from '@msgpack/msgpack';

// LsMsgPack's Guid: bin 16 in .NET's byte order (the first three groups are little-endian)
function dotnetGuid(b) {
  const order = [3, 2, 1, 0, -1, 5, 4, -1, 7, 6, -1, 8, 9, -1, 10, 11, 12, 13, 14, 15];
  return order.map(i => i < 0 ? '-' : b[i].toString(16).padStart(2, '0')).join('');
}

function dotnetGuidBytes(text) {
  const b = Uint8Array.from(text.replace(/-/g, '').match(/../g).map(h => parseInt(h, 16)));
  return Uint8Array.from([b[3], b[2], b[1], b[0], b[5], b[4], b[7], b[6], ...b.slice(8)]);
}

// LsMsgPack's decimal (extension type 1): flags (sign and scale), high 32 bits and low 64 bits, little-endian
function dotnetDecimal(ext) {
  const v = new DataView(ext.data.buffer, ext.data.byteOffset, 16);
  const flags = v.getInt32(0, true);
  const mantissa = (BigInt(v.getUint32(4, true)) << 64n) | v.getBigUint64(8, true);
  const scale = (flags >> 16) & 0xff;
  const digits = mantissa.toString().padStart(scale + 1, '0');
  const text = scale ? digits.slice(0, -scale) + '.' + digits.slice(-scale) : digits;
  return (flags < 0 ? '-' : '') + text;
}

const invoice = decode(data);
const id = dotnetGuid(invoice.Id);
const subtotal = dotnetDecimal(invoice.SubTotal); // a string, keeps all digits

const bytes = encode({ Id: dotnetGuidBytes(id), SubTotal: '64764.60', InvoiceDate: new Date() });
```

## Other libraries (not tested)

The same rules apply: read and write objects as maps keyed by the property names, Guids as 16 bytes in .NET's order, decimals as strings (or LsMsgPack's extension type 1), dates as timestamps.

- Go, [vmihailenco/msgpack](https://github.com/vmihailenco/msgpack): writes structs as maps keyed by field names (or `msgpack` tags) by default. `UseArrayEncodedStructs` and the `as_array` tag write arrays, which LsMsgPackDebug reads by position (`ObjectLayout.Array` is LsMsgPack's default for writing) when its `PropertyOrder` puts the properties in the order of the fields.
- Rust, [rmp-serde](https://github.com/3Hren/msgpack-rust): `to_vec` writes structs as arrays, use `to_vec_named` (maps).
- [MsgPack.Cli](https://github.com/msgpack/msgpack-cli), the older .NET library: writes arrays and enums by name by default. Use `SerializationMethod.Map`, and `EnumSerializationMethod.ByUnderlyingValue` or `EnumFormat.Name` here (LsMsgPack reads both forms, and recognizes MsgPack.Cli's `[MessagePackEnum]` and `[MessagePackEnumMember]`, see [Enums.md](Enums.md)).

## Fields

[Fields](schema.md#fields) are written after the properties. `SerializedFields.Public` writes the public ones, the default `Attributed` only those with an attribute that opts them in.

- MessagePack-CSharp (contractless) and Nerdbank.MessagePack write public fields after the properties: `LsMsgPackPresets.MessagePackCSharp()` and `Nerdbank()` set `SerializedFields.Public` and write the same bytes (`PresetFieldTests`). `Generic()` keeps `Attributed`.
- Json.NET writes public fields too, but **before** the properties and `PropertyOrder` can't put fields first: with `SerializedFields.Public` maps have the same names, arrays differ in their positions. `[NonSerialized]` fields are left out by `FilterIgnoredAttribute.LikeNewtonsoft` (`PresetFieldTests.Newtonsoft_*`).
- System.Text.Json writes fields only with `IncludeFields` (the public ones: `Public`) or `[JsonInclude]` (also non-public ones, since .NET 8: `Attributed`), after the properties, in the same order as LsMsgPackDebug (`PresetFieldTests.SystemTextJson_IncludeFieldsAndJsonInclude`).

## What settings cannot match

- The indexed schema: only LsMsgPackDebug reads it.
- Objects written as arrays in an order that no `PropertyOrder` gives (e.g. integer keys with gaps, or in another order than the declaration): LsMsgPackDebug reads arrays by position in its own order.
- Polymorphism: each library has its own convention (LsMsgPackDebug a `""` key in the object, MessagePack-CSharp and Nerdbank.MessagePack an array of a key and the object).
- `DateTimeOffset` arrays: MessagePack-CSharp's and Nerdbank's look the same, a reader needs to be told which one it gets (`DateTimeOffsetFormat`).
- Guids as strings (MessagePack-CSharp's default): configure the writer to write them as binary.
