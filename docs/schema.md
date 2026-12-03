# Schema, type ids and polymorphic class hierarchies

LsMsgPack and LsMsgPackDebug serialize .NET objects the same way the XML and JSON serializers do: as maps of property names and values, and write the same bytes. How those maps look on the wire is controlled by a couple of settings: `LsMsgPackOptions` for LsMsgPack and `MsgPackSettings` for LsMsgPackDebug (both derive from `MsgPackOptions` in LsMsgPack.Core). The code samples below use `MsgPackSettings` (LsMsgPackDebug); `LsMsgPackOptions` has the same properties. This document explains each option, what it costs and when to use it.

- [The options at a glance](#the-options-at-a-glance)
- [Plain maps](#plain-maps)
- [Type ids](#type-ids)
- [The indexed schema](#the-indexed-schema)
- [Polymorphic class-hierarchy support](#polymorphic-class-hierarchy-support)
- [Type resolvers](#type-resolvers)
- [Property names and filters](#property-names-and-filters)
- [Anonymous types](#anonymous-types)
- [Choosing your settings](#choosing-your-settings)

The examples below all serialize this small object model:

```csharp
public interface IPet { string Name { get; set; } }
public class Cat : IPet { public string Name { get; set; } public int Lives { get; set; } }
public class Dog : IPet { public string Name { get; set; } public bool GoodBoy { get; set; } }
public class Owner { public string Name { get; set; } public List<IPet> Pets { get; set; } }

var owner = new Owner
{
  Name = "Ann",
  Pets = new List<IPet> { new Cat { Name = "Mia", Lives = 9 }, new Dog { Name = "Rex", GoodBoy = true } }
};
```

The MsgPack data is shown in a JSON-like notation. `""` is the reserved key for a type id, and `"@"` holds the elements of a collection when the collection needs to be wrapped in a map.

The options at a glance
-----------------------

| Settings | Output for `owner` | Size | Polymorphism | Readable by other MsgPack implementations |
|---|---|---|---|---|
| `UseIndexedSchema = false`, `AddTypeIdOptions = Never` | [Plain maps](#plain-maps) | 52 bytes | No (only via a [signature resolver](#resolving-by-signature)) | Yes, it is plain MsgPack |
| `UseIndexedSchema = false`, `AddTypeIdOptions = IfAmbiguous` | [Maps with type names](#type-ids) | 62 bytes | Yes | Yes, the type name is just an extra `""` key |
| `UseIndexedSchema = false`, `AddTypeIdOptions = Always` | Maps with type names on every object | 84 bytes | Yes | Yes |
| `UseIndexedSchema = true`, `AddTypeIdOptions = IfAmbiguous` (**default**) | [Schema followed by the body](#the-indexed-schema) | 80 bytes | Yes | Not really, they would need to understand the schema |
| `UseIndexedSchema = true`, `AddTypeIdOptions = Always` | Schema followed by the body | 108 bytes | Yes | Not really |

For a single small object the schema is overhead. It pays off once objects repeat: the same owner with 100 pets is **2508 bytes** as plain maps with type names and **1252 bytes** with the indexed schema.

Both sides must use the same `UseIndexedSchema` setting. Data written with the schema starts with the schema map, and data written without it does not. Reading data with the wrong setting throws a `MsgPackException`.

### Why not just use `List<object>`?

Every setting above that writes type ids lets the *data* decide which class is created, wherever the declared type allows it. With `List<IPet>` (or `IPet[]`), only implementations of `IPet` fit, and a type id naming anything else is refused before it's created. With `List<object>`, every element can carry a type id for any type the reader can find, because everything is assignable to `object`. Whoever writes the data then chooses which constructors and property setters run on your side. The same goes for `object[]`, `Dictionary<string, object>`, non-generic collections and `Deserialize<object>()`.

It also costs more. The writer can't leave out a type id for an element whose type it can't tell from the declaration, and the reader looks up a type for every element instead of using the declared one.

Declare the most specific type you can. When you need `object` and read data you don't trust, limit the allowed types with a `TypeGuard`. See [Security: type injection](security.md).

Plain maps
----------

```csharp
var settings = new MsgPackSettings { UseIndexedSchema = false, AddTypeIdOptions = AddTypeIdOption.Never };
```

```
{"Name": "Ann", "Pets": [{"Name": "Mia", "Lives": 9}, {"Name": "Rex", "GoodBoy": true}]}
```

Pros:
- Any MsgPack implementation can read and write it. It maps one-to-one onto JSON.
- Tolerant to versioning. Properties are matched by name, so adding, removing or reordering properties doesn't break older readers or writers.

Cons:
- Property names are repeated for every object, which makes large collections big.
- No type information is included. A property declared as an interface, an abstract class or `object` can't be deserialized unless a custom [type resolver](#resolving-by-signature) recognizes the type from its properties. For the example above, reading it back throws *"Cannot create an instance of an interface or abstract type"*.

This is what the web formatters send for `application/msgpack` and `application/x-msgpack`, with every value and `Guid` and `decimal` as text (`LsMsgPackPresets.Generic()`, see [Web formatters](WebFormatters.md)).

Type ids
--------

```csharp
var settings = new MsgPackSettings { UseIndexedSchema = false, AddTypeIdOptions = AddTypeIdOption.IfAmbiguous };
```

```
{"Name": "Ann", "Pets": [{"": "Cat", "Name": "Mia", "Lives": 9}, {"": "Dog", "Name": "Rex", "GoodBoy": true}]}
```

When the runtime type of a value differs from the declared type of the property (or collection element) it's assigned to, the type id is stored under the `""` key. When deserializing, the type id tells LsMsgPack which class to create.

`AddTypeIdOption` is a flags enum:

| Flag | Meaning |
|---|---|
| `Never` | Never add a type id. Only safe when there are no interfaces, abstract classes or base classes with derived instances in your model, or when a [signature resolver](#resolving-by-signature) is used. |
| `IfAmbiguous` | Add a type id only when the runtime type differs from the declared type (default). This is usually the best choice. |
| `Always` | Add a type id to every object, even when the declared type already says what it is. It rarely adds information but makes the data self-describing. |
| `FullName` | Combine with one of the above to use `Namespace.TypeName` instead of `TypeName`. Only needed when the same class name exists in more than one namespace. The payload gets larger (except with the schema, where each name is stored once). |
| `NoDefaultFallBack` | Combine with one of the above to use only the ids returned by your own [type resolvers](#custom-type-resolvers). If none of them returns an id, nothing is written instead of the type name. |

Values that aren't maps (such as a collection or a primitive assigned to `object`) are wrapped when they need a type id: `{"": "List<IPet>", "@": [...]}`.

Pros:
- Polymorphism works out of the box, with no attributes needed.
- The data is still plain MsgPack. Other implementations see an extra `""` entry that they can ignore.

Cons:
- Type names are repeated on every polymorphic object.
- Type names are part of your contract. Renaming a class (or moving it to another namespace with `FullName`) breaks existing data unless a [type resolver](#type-resolvers) maps the old name.

The indexed schema
------------------

```csharp
var settings = new MsgPackSettings(); // UseIndexedSchema = true and AddTypeIdOptions = IfAmbiguous are the defaults
```

```
{"Owner": ["Name", "Pets"], "Cat": ["Name", "Lives"], "Dog": ["Name", "GoodBoy"]}
{0: "Ann", 1: [{"": 1, 0: "Mia", 1: 9}, {"": 2, 0: "Rex", 1: true}]}
```

The output is two MsgPack items. First comes a small schema, which maps each type name to its property names. Then comes the body. In the body, property names are replaced by their index in the type's property list, and type ids are replaced by the type's index in the schema. Every name is written only once per message, no matter how many objects use it.

Pros:
- Much smaller for anything with repeating objects (about half the size in the 100-pet example). Type ids cost about 1 byte, so `IfAmbiguous` is almost free.
- Still tolerant to versioning. The schema carries the property names, so properties are matched by name when reading even though the body uses indexes. Each message carries its own schema, so the writer and reader don't need to share a schema file.
- `FullName` costs little because each full name appears once.

Cons:
- Other MsgPack implementations can parse the data but won't understand it without extra work: they see a schema map followed by a map with integer keys. Use it between LsMsgPack endpoints, or switch it off for public APIs (the web formatters do this for `application/msgpack`).
- For a single small object, the schema is larger than what it saves.
- Resolving by signature isn't possible. The property keys are schema indexes, so the reader can't guess the type from its property names. Serializing a polymorphic value without a type id (`AddTypeIdOption.Never`) with the schema switched on throws a `MsgPackException` right away rather than producing data that would be read as the wrong type.
- The types named in the schema must be resolvable when reading where they are needed (see [type resolvers](#type-resolvers)): for a type id, or to read into another class (below). Otherwise, deserializing throws with a hint to pre-register the type. A type that is read into a class of the same name is found by that name.
- Reading into **another class** than the writer used (e.g. a DTO into an entity): the values of an object only say which property of the writer's class they are. The root is the first class of the schema (with [schema version 2](#version-2-the-declared-types) its root entry; a collection written with its elements and its properties gets its entry after the classes of its elements, except in a [complete schema](WebFormatters.md#complete-schemas), and is found there), and the other classes follow from the properties both classes have (the writer's class of `Address` is the declared type of the writer's `Address`, also for elements of collections and values of dictionaries). Classes are paired where both sides hold one object of them, or both a collection of them. A collection written by its properties (`[SerializeEnumerable(SerializeProperties = true)]` or `SerializeElements = false`) is an object of its own entry, paired like a class, and its elements follow from its properties or from the writer's elements (`"@"`); read from a list, its elements are paired with the list's. The values are then matched by name, like for the same class (ignoring case with `PropertyNameCaseInsensitive`). A reader that doesn't have the writer's classes (a client of a server: their names don't resolve) pairs its classes by the types of [schema version 2](#version-2-the-declared-types) instead (the root by the root entry, a property by the entry its described type holds; a type id of such an entry gives the reader's class paired with it, when it fits): ask for it with `Accept: application/x-lsmsgpack; schema=described` (the .NET client: `formatter.CreateHandler(true)`, see [WebFormatters.md](WebFormatters.md#schema-version-2-for-clients-without-the-classes)). With version 1 only the root is paired then. An object whose class can't be paired with one of the writer's (e.g. one class of the reader for two classes of the writer) throws a `MsgPackException` rather than being read by position. Read with an `out ReadDifferences` to skip such objects (left `null`) and get them reported, see [ReadDifferences.md](ReadDifferences.md).

`null` is written without a schema (a single MsgPack `nil`), and deserializing it returns `null`.

### Version 2: the declared types

A .NET reader only needs the names: its classes know the rest. A reader without the classes (e.g. JavaScript) can't tell from a `nil` whether the writer left out `0`, `false` or `null`, or whether a nested array is an object or a list. Version 2 of the schema tells it:

```csharp
var settings = new MsgPackSettings { SchemaVersion = SchemaVersion.Described }; // also LsMsgPackOptions; SchemaVersion.Names (version 1) is the default
```

```
{"Invoice": [["Id", "guid"], ["Due", ["?", "datetime"]], ["Lines", ["list", 1]], ["Country", "string", "NL"]],
 "Line":    [["Qty", "int"], ["Text", "string"]],
 "":        [["@", ["list", 0]]]}
```

- The same map as version 1, with the same keys in the same order, so the type ids of the body don't change.
- Each property is `[name, type]`, or `[name, type, default]` for a property with `[DefaultValue]` that the writer leaves out (`FilterDefaultValues`). The default is encoded as the body would encode it.
- An entry that isn't an object (a collection or a value that got a type id, e.g. a `List<int>` in a property declared as `object`) starts with `["@", type]`: the type of the content of `{ "": typeId, "@": content }`. It isn't a property: property ids are the positions of the other items.
- The last entry has the key `""` (no type has an empty name) and holds `[["@", type]]`: the declared type of the root. Type ids never refer to it.
- A collection that `[SerializeEnumerable]` writes with its properties (`SerializeProperties = true` or `SerializeElements = false`) is a map like an object: it is described as its entry (an index, not `["list", T]`), and its entry has the `["@", ["list", T]]` item only when the elements are written too.

Types:

- A kind: `string`, `bool`, `int` (32 bits and smaller, and `uint`), `long`, `ulong`, `float` (`float`, `double`, `Half`), `decimal`, `char`, `bigint`, `guid`, `bin`, `uri`, `datetime` (extension type 6, `DateTime.ToBinary()` big-endian: 62 bits of ticks and the Kind in the top 2 bits, a `Local` value's ticks in UTC; or a timestamp with `DateTimeFormat.Timestamp`), `dto` (`DateTimeOffset` as `[timestamp, offset minutes]` or a bare timestamp), `dto-clock` (`DateTimeOffsetFormat.ClockTimeAndOffset`), `timespan` (ticks), `dateonly` (day number), `timeonly` (ticks), `any` (`object`, interfaces, abstract classes, custom extensions, multidimensional arrays, a class the schema never wrote). Enums are their underlying kind, or `string` when they're written by name ([Enums.md](Enums.md)). A reader should read a kind it doesn't know as `any`.
- An integer `k`: an object of entry `k`.
- `["?", T]`: `Nullable<T>`.
- `["struct", k]`: a struct of entry `k` (its default is an object, not `null`). `["struct", [items]]`: a struct the schema has no entry for (only written as its default so far), with its properties as an entry has them.
- `["list", T]`, `["dict", K, V]`, `["pair", K, V]`, `["tuple", T1, T2, ...]` (the 8th item of a long tuple is a nested tuple).

Both versions are read by both serializers with any settings: `SchemaVersion` only decides what is written. The version is part of the schema id (SHA-256 over the version byte and the schema), so the same classes have different ids in version 1 and 2. Readers tell the versions apart by the last entry `""`. Version 2 is larger (5 to 10 bytes per property), and with a `SchemaStore` it's made once per schema; inline, LsMsgPack keeps the ones it made, while LsMsgPackDebug makes it for every call. MsgPack Explorer, the VS Code extension and the MCP server show the declared types, use them instead of inferring the types of objects, and show the defaults of left-out values.

Polymorphic class-hierarchy support
-----------------------------------

One of my frustrations with other serializers is that they don't handle class hierarchies very well. For example, the `System.Xml.Serialization` classes needed an `XmlInclude` attribute on a base class, or `XmlArrayItem` attributes on a property holding a list of derived classes. You had to add an attribute for every possible derived type, and not forget one when adding new types. Other serializers had other solutions, but they almost always needed extra code. LsMsgPack supports class hierarchies out of the box.

Suppose you have an interface `IPet` with classes `Cat`, `Dog` and `Fish` that implement it. A class containing an array (or another collection) of pets serializes and deserializes correctly without any extra code, as long as [type ids](#type-ids) are enabled (they are by default).

To deserialize, the type id has to become a `Type` again. A type id is the short name of the type by default (`Cat`), and it's looked up in this order:

1. Names resolved before (the fastest).
2. Your own classes: a short name that exactly one class of the assemblies cached so far has, outside the framework, is that class, also when a public class of the framework has the same name (your own `Version` class is found, not `System.Version`). The assemblies of the type you deserialize are cached before anything is read, and of the types it reaches: generic arguments, element types, base classes and the types of public properties (not the framework's), once per type.
3. Types that `Type.GetType` finds by itself, and the public types of the framework's core library and its collection and numerics assemblies.
4. The assembly of the declared type (and of its generic arguments): all its types are cached by name the first time.
5. The names of all types in the assemblies cached so far.

So the implementations of `IPet` are found without any registration when they're in the assembly of `IPet` (declared as `IPet`, `List<IPet>`, `IPet[]`...), or in the assembly of the class you deserialize:

```csharp
public List<IPet> Pets { get; set; }   // Cat and Dog are found in the assembly that defines IPet
```

Register an assembly yourself when that isn't the case, once, before deserializing:

```csharp
// The property is declared as object, so the reader has no assembly to look in:
public IEnumerable<object> Pets { get; set; } = new HashSet<IPet> { new Cat(), new Dog() };

MsgPackTypes.CacheAssemblyTypes(typeof(IPet));  // LsMsgPack.Core, for both serializers
```

`MsgPackSerializer.CacheAssemblyTypes` (LsMsgPackDebug) and `LsMsgPackSerializer.CacheAssemblyTypes` (LsMsgPack) do the same: there is one cache. A [type guard](security.md) registers what it allows: `new AllowedTypesGuard().AllowAssemblyOf(typeof(IPet))` makes the types of that assembly known by name as well, `Allow(typeof(Cat))` only `Cat`.

The same applies when implementations of `IPet` live in other assemblies than `IPet` itself (e.g. plugins), and nothing you deserialize reaches them: register each of them. `Deserialize<List<Cat>>()` finds `Cat` (it's reachable from the root type).

- **Short names should be unique** among the cached assemblies. When several cached classes have the name, the one that fits where the value goes is used: a type id names the type of an instance, so abstract classes and interfaces don't count (your own `Attribute` class is found, not `System.Attribute`), nor do classes that can't be assigned to the declared type. When more than one fits (e.g. two classes called `Cat` in a property of type `object`), reading throws "Type assignment dilemma". Use `AddTypeIdOptions = AddTypeIdOption.FullName` (bigger payloads) or your own `IMsgPackTypeResolver` in `TypeResolvers`.
- **Names in the schema** are resolved the same way, and a process resolves a name to one type. A reader that declares another type with that name gets the entry anyway: `System.Numerics.Vector3` and `UnityEngine.Vector3` are both `Vector3`, so whichever was resolved first, a property declared as the other one reads its values by the entry's names (the type is the declared one, never one the data picks). Not when the schema has two entries with the name (both types in one payload), nor for a type id in a member declared as `object` or an interface: use full names there.
- **Let it search**: the included [`WildGooseChaseResolver`](#wildgoosechaseresolver) searches all assemblies loaded in the AppDomain for a name it can't find otherwise (and caches the assemblies it searched). Convenient, but slower the first time, and it keeps more names in memory.
- **Your own mapping**: implement `IMsgPackTypeResolver` to choose the ids and the types (e.g. a fixed table of names, or [`XmlRootAttributeTypeResolver`](#xmlrootattributetyperesolver) to use the names of `[XmlRoot]`).

Type resolvers
--------------

Type resolvers (`IMsgPackTypeResolver`) decide which id is written for a type and which type an id is read back as. Configure them in `MsgPackSettings.TypeResolvers` (or `MsgPackSettings.Default_TypeResolvers` for all new settings). They're consulted from last to first. If none of them returns a result, the built-in name resolver described above is used.

Whichever resolver picks the type, the result must be assignable to the declared type, and names that would load an assembly are refused. To limit the types the data may pick further (e.g. for properties declared as `object`), set a type guard (`MsgPackOptions.TypeGuard`, such as `AllowedTypesGuard`). A resolver is the wrong place for that: resolvers are asked in turn until one returns a type, so one of them can't veto what another one returns. See [Security: type injection](security.md).

### WildGooseChaseResolver

```csharp
settings.TypeResolvers = new IMsgPackTypeResolver[] { new WildGooseChaseResolver() };
```

When a name can't be found, this resolver searches `AppDomain.CurrentDomain.GetAssemblies()` and caches each assembly it searches until it finds the type.

- Pro: no pre-registering needed.
- Con: slow the first time a type is missed, and it caches lots of types you may never need. Handy during development, but not recommended for production.
- Con: the data can then name types in every loaded assembly. Don't use it for data you don't trust, or limit the types with a [type guard](security.md#the-type-guard).

### XmlRootAttributeTypeResolver

```csharp
var resolver = new XmlRootAttributeTypeResolver();
resolver.RegisterAssembly(typeof(IPet).Assembly); // or resolver.RegisterType(typeof(Cat));
settings.TypeResolvers = new IMsgPackTypeResolver[] { resolver };

[XmlRoot("cat")]
public class Cat : IPet { ... }
```

This resolver uses the name from the `[XmlRoot("...")]` attribute as the type id.

- Pro: short, stable names that don't change when you rename or move a class, and you may already have these attributes for the XML serializer.
- Pro or con: using different names than the class names obfuscates the type (intentionally or not) making debugging harder, but may also be used for intentionally obscuring information. E.g. one may call the `Dog` class "cat" and the `Cat` class "dog", or just a single character like "%".
- Con: types must be registered before deserializing, and only types with the attribute are handled (the others fall back to the default name).

### Custom type resolvers

To get full control over the ids (for example to keep the payload minimal with numbers), implement `IMsgPackTypeResolver` yourself:

```csharp
public class PetResolver : IMsgPackTypeResolver
{
  public object IdForType(Type type, FullPropertyInfo assignedTo, MsgPackSettings settings)
  {
    if (type == typeof(Dog)) return 1;
    if (type == typeof(Cat)) return 2;
    return null; // leave it to the next resolver (ultimately the type name)
  }

  public Type Resolve(object typeId, Type assignedTo, FullPropertyInfo assignedToProp, Dictionary<object, object> properties, MsgPackSettings settings)
  {
    switch (typeId)
    {
      case null: return null;
      case string _: return null; // a name written by another resolver
    }
    switch (Convert.ToInt32(typeId))
    {
      case 1: return typeof(Dog);
      case 2: return typeof(Cat);
    }
    return null;
  }
}
```

- Pro: the smallest and fastest option without a schema, and fully under your control (including mapping old names after a rename).
- Con: you need to maintain the mapping.

With the indexed schema, the id in the body is always the schema index. A custom resolver can still supply the *name* stored in the schema (when `IdForType` returns a string), which is how `XmlRootAttributeTypeResolver` works together with the schema. Numeric ids from a custom resolver aren't used there, because the schema already makes type ids about 1 byte.

### Resolving by signature

`Resolve` receives the properties of the object being deserialized, so a resolver can recognize a type from its signature even when no type id was written:

```csharp
public Type Resolve(object typeId, Type assignedTo, FullPropertyInfo assignedToProp, Dictionary<object, object> properties, MsgPackSettings settings)
{
  if (properties.ContainsKey("Lives")) return typeof(Cat);
  if (properties.ContainsKey("GoodBoy")) return typeof(Dog);
  return null;
}
```

Use this with `UseIndexedSchema = false` and `AddTypeIdOptions = AddTypeIdOption.Never` to read polymorphic data written by other implementations that don't add type ids.

This is the way typical serialization libraries often solve polymorphism (ISerializationBinder). The extra code needed and trouble of maintaining this code is the reason for our [indexed schemas](#the-indexed-schema) and `AddTypeIdOption.IfAmbiguous` features. However the freedom to write custom resolvers is fully supported.

Property names and filters
--------------------------

These settings also affect the size and the contract of the data:

- **Property names**: by default, the .NET property name is used. Add an `AttributePropertyNameResolver` to `MsgPackSettings.PropertyNameResolvers` to use the name from `[JsonPropertyName]` (System.Text.Json), `[JsonProperty]` (Json.NET), `[XmlAttribute]`, `[XmlElement]`, `[XmlArray]` or `[DataMember]` (only in a `[DataContract]` type, as DataContractSerializer reads it), in that order; an attribute without a name keeps the .NET name, as those serializers do. Or from a custom attribute of your own (`new AttributePropertyNameResolver(typeof(MyNameAttribute), nameof(MyNameAttribute.Name))`), which comes first. With the indexed schema, these names are the names in the schema and the keys are their indexes, as for the other properties (so short attribute names make the schema smaller, and readers without the attributes find the properties by these names); any string id a property id resolver gives is used this way, other ids (numbers) are written as the keys. To convert the .NET names (camelCase, snake_case...) set `PropertyNamingPolicy` (`MsgPackNamingPolicy.CamelCase`...): the names a resolver gives stay as they are, see [NamingPolicies.md](NamingPolicies.md).
- **Static filters** (`StaticFilters`) decide once per type which properties are serialized. By default, properties with a setter that is not public (`FilterNonSettable`) are skipped, except those a constructor takes ([immutable classes](#immutable-classes)). Properties without any setter are written: those of [anonymous types](#anonymous-types), those a constructor takes, and [computed properties and get-only collections](#computed-and-get-only-properties) (`GetOnlyProperties`). Non-public properties are left out unless you opt in ([non-public properties](#non-public-properties), `NonPublicProperties`), and fields are serialized when an attribute opts them in ([fields](#fields), `SerializedFields`). Left out are also properties with an "ignore" attribute of another serializer (`FilterIgnoredAttribute`): `[XmlIgnore]`, `[JsonIgnore]` (System.Text.Json and Json.NET), `[IgnoreDataMember]`, `[IgnoreMember]` (MessagePack-CSharp), `[PropertyShape(Ignore = true)]` (Nerdbank.MessagePack) and any other attribute with "Ignore" in its name. And static properties are skipped (`FilterStatic`, see [Security](security.md#what-else-to-keep-in-mind)). Keep `FilterStatic` in the list if you set your own static filters.
- **Dynamic filters** (`DynamicFilters`) decide per value. By default, `FilterDefaultValues` omits properties that are `null`, their type's default value, or the value of their `[DefaultValue]` attribute. An empty string is written, as the JSON serializers do (`new FilterDefaultValues(omitEmptyStrings: true)` omits it too, it is then read back as the value the constructor sets, often `null`). Use `FilterNullValues` instead to omit only `null` values, or use no dynamic filters to write every property. Add `FilterShouldSerialize` to call the `bool ShouldSerialize{Name}()` methods of the classes, as Json.NET does: a value is left out when its method returns false (see [below](#shouldserialize-methods)). A filter of your own that implements `IMsgPackPropertyIncludeWithOwner` also gets the object that owns the property. The filters are asked for every value written in a map; in the array layout they are not asked for a `null` value, which is a nil whatever they answer.
- **Collections**: `[SerializeEnumerable]` on a collection class or property sets the element type, and controls whether the collection's own properties and/or its elements are serialized.

### ShouldSerialize methods

Models made for Json.NET may decide per object whether a property is written, with a public method `bool ShouldSerialize{Name}()` (instance or static, no parameters; `{Name}` is the .NET name of the property or field). `FilterShouldSerialize` calls them as Json.NET does: the method of the class that declares the property (declared there or inherited; an override is called, a method of a derived class for an inherited property is not). A value it leaves out has no key in a map and is a nil in the array layout, as for the other dynamic filters (so in the array layout the method is not called for a `null` value). Only writing is affected.

```csharp
public class CustomerGroupDiscount
{
  public decimal Percentage { get; set; }
  public Group Group { get; set; } // the group refers to its discounts: without the method the loop is too deep to write

  public bool ShouldSerializeGroup() { return false; }
}

MsgPackSettings settings = new MsgPackSettings()
{
  DynamicFilters = new IMsgPackPropertyIncludeDynamically[] { new FilterDefaultValues(), new FilterShouldSerialize() }
};
```

The methods are looked up once per property, and only the properties that have one are checked per object: LsMsgPack writes the others with its usual code (generated or compiled). With `FilterShouldSerialize` alone or together with `FilterDefaultValues`, it calls an instance method of a class typed, also in its compiled writers (a list of objects with 3 such methods among 8 properties writes as fast as without them); with other dynamic filters, for structs and for static methods the value is boxed for the filters. The source generator keeps the methods of the classes it describes when the application is trimmed.

### Cycles

An object that refers back to an object containing it (a parent, the object itself) is a cycle: by default writing it throws a `MsgPackException` at `MaxDepth` (256 levels). Break it where it starts with `[JsonIgnore]` or a [ShouldSerialize method](#shouldserialize-methods), keep it with `ReferenceHandling.Preserve` (the second occurrence is a reference to the first, read back as the same instance: see [References.md](References.md)), or set `ReferenceHandling.IgnoreCycles`: a reference to an object that is being written is then written as nil, as System.Text.Json's `ReferenceHandler.IgnoreCycles` does (also in maps: the key stays, with nil). Read back, that reference is null.

```csharp
MsgPackSettings settings = new MsgPackSettings() { ReferenceHandling = ReferenceHandling.IgnoreCycles }; // LsMsgPackOptions too
```

Only the objects on the current path count: an object referenced from two places side by side (not containing each other) is written twice, there are no references in the data (that's what `Preserve` does). Objects with properties are tracked (not structs and collections); LsMsgPack does not track a class whose properties are all numbers, strings, enums, dates, Guids or `byte[]` (nothing below it can be it). The option costs time per tracked object (LsMsgPack, a tree of small nodes: about 7 ns per node, 11-16% more in the map layout, 15-21% in the array layout), so it is off by default.

### Ignoring the same properties as another serializer

To leave out the same properties as the serializer your classes were made for, replace `FilterIgnoredAttribute` by one of its presets: `LikeNewtonsoft` (`[Newtonsoft.Json.JsonIgnore]` and `[IgnoreDataMember]`), `LikeSystemTextJson`, `LikeXmlSerializer`, `LikeDataContract`, `LikeMessagePackCSharp` or `LikeNerdbank` (tested against those libraries). Or pick the attributes yourself with `IgnoreAttributes` flags, and add the names of your own attributes:

```csharp
MsgPackSettings settings = new MsgPackSettings()
{
  // A new array: the serializers cache the result per filter array, do not change the default array in place
  StaticFilters = new IMsgPackPropertyIncludeStatically[] { new FilterNonSettable(), FilterIgnoredAttribute.LikeNewtonsoft, new FilterStatic() }
};

// [XmlIgnore] and [JsonIgnore] of both JSON serializers, and the project's own [SkipInMsgPack]
FilterIgnoredAttribute custom = new FilterIgnoredAttribute(IgnoreAttributes.XmlIgnore | IgnoreAttributes.SystemTextJson | IgnoreAttributes.Newtonsoft, "SkipInMsgPack");
```

The libraries also differ in where they look for the attributes. Json.NET also sees them on the property a property overrides (for inherited attributes, so not `[IgnoreDataMember]`) and on an interface property of the same name, Nerdbank.MessagePack on the overridden property, DataContractSerializer on the overridden property (also `[IgnoreDataMember]`), and System.Text.Json, XmlSerializer and MessagePack-CSharp only on the property itself. The presets look where their library does. The default filter and the constructors without `IgnoreAttributeLookup` look everywhere (`IgnoreAttributeLookup.All`), so the override of an ignored property is ignored too. To look only at the property itself:

```csharp
FilterIgnoredAttribute declaredOnly = new FilterIgnoredAttribute(IgnoreAttributes.All, IgnoreAttributeLookup.Declared);
```

The attributes are recognized by their names, LsMsgPack does not reference the libraries that define them. System.Text.Json's `[JsonIgnore]` only leaves a property out with `Condition = JsonIgnoreCondition.Always` (its default): `Never`, `WhenWritingNull` and `WhenWritingDefault` keep it (the latter two leave out values, which is up to the dynamic filters). The filters are the same for reading and writing. `MsgPackSettings.Default_StaticFilters` holds the defaults of new settings.

Anonymous types
---------------

An anonymous object (`return Ok(new { Id = 1, Name = "x" });`) is written with its properties, although they have no setters, and read into any class with the same property names (ignoring case with `PropertyNameCaseInsensitive`), as JSON reads it.

No reader has the class (the compiler makes it, internal to the writer's assembly), so it never gets a type id. How it's written depends on where it is:

- **Where its type is declared**: the root (`Ok(new { ... })`, `Serialize(new { ... })`) and the elements of a root collection (`Ok(items.Select(i => new { i.Id }))`). It's written like any class, in the layout of the settings. With the indexed schema it gets an entry named without the compiler's prefix (`AnonymousType0<Int32, String>`, not `<>f__AnonymousType0<Int32, String>`), and the reader pairs its class with the root entry (see [reading into another class](#the-indexed-schema)).
- **Everywhere else**: a property or element declared as `object` (`new ApiResult { Data = new { ... } }`), an anonymous object inside another one or inside an object of a generic class of one (`Page<T>` with an anonymous `T`), and the elements of a collection of them assigned to `object`. Here it's written as a map of its property names and values, not in the schema and with any layout. A reader without the class can't pair those with its classes through the schema, so the names do it. A reader of `object` gets the names: `{"Id": 1, "Name": "x"}`.

```
return Ok(new { Total = 5, Customer = new { Id = 2, Name = "c" } });

{"AnonymousType1<Int32, AnonymousType0<Int32, String>>": ["Total", "Customer"]}
[5, {"Id": 2, "Name": "c"}]
```

With the schema, the keys of other objects are indexes. So a map whose keys are all strings is read by name, whatever class it's read into, and that class needs no entry. The dynamic filters leave out values as in any map. Property id resolvers give the names, as without the schema.

Reading into an anonymous type (`Deserialize(bytes, template.GetType())`) sets its fields as its constructor does. It needs `ObjectCreation.ConstructorOrUninitialized` (the default) or `Uninitialized`, because an anonymous type has no parameterless constructor.

Immutable classes
-----------------

A class or struct whose properties are set by its constructor (get-only, or with a private setter) is written with those properties, and read by calling that constructor, as System.Text.Json does. So is a class whose only constructor takes the values of its properties (a record with positional parameters, or `Owner(string name)` with a settable `Name`):

```csharp
public class Money
{
  public Money(decimal amount, string currency) { Amount = amount; Currency = currency; }
  public decimal Amount { get; }
  public string Currency { get; }
}
```

- **The constructor**: the one with `[JsonConstructor]` (System.Text.Json or Json.NET) or `[SerializationConstructor]` (MessagePack-CSharp). Without one, it's the only public constructor, if the type has no public parameterless constructor. With several public constructors and none marked, no constructor is called: the properties without a setter are [computed properties](#computed-and-get-only-properties) (written, not read), those with a private setter are left out.
- **Parameters and properties**: a parameter takes the property with the same name (ignoring case, the exact name first) and the same type. The constructor is used when it takes a property without a public setter, and for a class (or a marked constructor) when each of its parameters takes a property or has a default value. A constructor with a parameter for something else (a service, a value no property holds) isn't called: such a class is created without a constructor. A struct whose properties all have setters is created by its default constructor, as System.Text.Json does.
- **Reading**: the values are read first, then the constructor is called, then the properties it does not take are set (LsMsgPack calls the constructor as soon as the values of its parameters are read, and sets the properties after them directly). A property the data does not have (left out as a default value, or after the end of a trimmed array) passes the value the writer leaves out: its type's default, or its `[DefaultValue]` (as a nil sets it), not the parameter's default. A parameter that takes no property gets its default value. An exception of the constructor is passed on as it is.
- A constructor that takes a property without a public setter is called also with `ObjectCreation.Uninitialized`: the values can't be set otherwise. Other classes are created uninitialized with that setting.
- The code of the source generator writes these types but doesn't read them: LsMsgPack's runtime readers do, and compile a reader for them after `CompileReadersAfter` objects as for any class (the values in typed locals, a direct constructor call: about as fast as a class with setters).
- Not for framework types (refused, or written as their plain value), collections, or anonymous types (whose fields are set).

Computed and get-only properties
--------------------------------

Properties without a setter (`{ get; }` or `=> ...`) are written, as System.Text.Json and Json.NET write them, so readers without the class (JavaScript, other languages, a DTO with setters) get them:

```csharp
public class Cart
{
  public List<Line> Lines { get; } = new List<Line>();       // a get-only collection: written, and filled when read
  public Address ShipTo { get; } = new Address();             // a get-only object: written, skipped when read (or read into, see Populate.md)
  public decimal Total => Lines.Sum(l => l.Amount);           // computed: written, skipped when read
  public string Customer { get; set; }
}
```

- **Get-only collections**: a property whose type is a collection or dictionary with Add (`List<T>`, `ICollection<T>`, `HashSet<T>`, `Dictionary<K, V>`, `IDictionary<K, V>`..., not an array). Reading clears the collection the getter returns and adds the items read, so the items its constructor adds are not doubled (Json.NET adds to them). A dictionary keeps its comparer. A read-only or fixed size collection (an array behind `IList<T>`, `ReadOnlyCollection<T>`), a getter returning null, or a nil in the data leave the property as the constructor made it.
- **Get-only objects**: an auto-property without a setter (or a readonly field) holding a class or interface of the application. Skipped when read by default, as System.Text.Json skips them; with `MsgPackOptions.Populate = PopulateMembers.GetOnly` (or `[MsgPackPopulate]` on the member or class) reading reads into the object the getter returns: the members the data has get their values, the others keep theirs ([Populate.md](Populate.md)). A struct, an immutable class (created by its constructor taking the values), a type with a converter, a getter returning null or a nil in the data leave the property as it is.
- **Computed properties**: any other property without a setter (a getter written by hand, `=> ...`, unless `[MsgPackPopulate]` asks to read into what it returns). Its value is skipped when read (also by the source generator's code), and not reported as a [difference](ReadDifferences.md). The getter runs for every object that is written, so it must not throw (a cycle throws as with the JSON serializers). A computed property of a type the serializers never write is left out: `Type`, `MemberInfo` (and their subclasses), delegates, and arrays of them (`public Type ItemType => typeof(T);`). System.Text.Json throws on a `Type`, Json.NET writes its assembly-qualified name. A `Type` with a setter is still refused (the data would pick the type, see [security](security.md)).
- Not: properties with a private setter (left out, unless a constructor takes them), static properties, properties declared by framework types (`Exception.Message`, `List<T>.Count`: framework types without settable properties are refused or written as their plain value), properties of anonymous types and those a constructor takes (always written, see above).
- **The option**: `FilterNonSettable` takes a `GetOnlyProperties` (`All` by default; `Collections`, `Computed`, or `None` to leave them out):

```csharp
settings.StaticFilters = new IMsgPackPropertyIncludeStatically[] { new FilterNonSettable(GetOnlyProperties.Collections), new FilterIgnoredAttribute(), new FilterStatic() };
```

Readers need the same setting. A reader with another one skips these properties with the indexed schema or the map layout; in the array layout without the schema the positions differ, as for any change of a class's properties.

Non-public properties
---------------------

By default only public properties are serialized, and only with a public setter (or none, see above). `FilterNonSettable` can also take the non-public ones (off by default):

```csharp
public class Account
{
  public string Name { get; set; }
  [JsonInclude] private int Pin { get; set; }               // System.Text.Json's opt-in
  [DataMember] internal string Note { get; set; }            // DataContractSerializer's
  [JsonInclude] public string Owner { get; private set; }   // a public property with a private setter
  private string Cache { get; set; }                         // only with NonPublicProperties.All
}

settings.StaticFilters = new IMsgPackPropertyIncludeStatically[] { new FilterNonSettable(GetOnlyProperties.All, NonPublicProperties.Attributed), new FilterIgnoredAttribute(), new FilterStatic() };
```

- **`NonPublicProperties.None`** (the default): only public properties.
- **`NonPublicProperties.Attributed`**: also the properties with an attribute that opts them in for another serializer, and their non-public setters: `[JsonInclude]` (System.Text.Json), `[JsonProperty]` (Json.NET), `[DataMember]` (DataContractSerializer), `[Key]` (MessagePack-CSharp, Nerdbank.MessagePack), `[PropertyShape]` (Nerdbank.MessagePack, not with `Ignore = true`), and any other attribute with "Include" in its name, so you can make your own (`[MsgPackInclude]`). Like the ignore attributes, they are recognized by their names: LsMsgPack doesn't reference those libraries. A property with an opt-in and an ignore attribute is left out (`FilterIgnoredAttribute`).
- **`NonPublicProperties.All`**: every non-public instance property (private, protected, internal), and every non-public setter.
- Private properties of base classes are included too (they are found per class). The non-public properties come after the public ones (`PropertyOrder.Reflection`; the other orders sort them with the others).
- Never: static properties, indexers, explicit interface implementations (`int IFace.Value { get; set; }`), properties the compiler generates (the `EqualityContract` of a record), and the non-public properties of the framework's classes (a class deriving from `Exception` doesn't get its internal state).
- A non-public property without a setter is a [computed property or get-only collection](#computed-and-get-only-properties): written, and skipped or filled when read.
- Both serializers read the same properties with the same settings, and the [source generator](SourceGenerator.md) covers them (`UnsafeAccessor` on .NET 8 and later). Which properties are serialized is decided once per type and filter array, as for the other static filters: no cost per object.
- **Security**: with `All`, the data can set any property of the classes it's read into, including state the class keeps to itself. Use it for classes made for serialization. `Attributed` only sets what you marked.

Readers need the same setting. A reader without it skips these properties with the indexed schema or the map layout; in the array layout without the schema the positions differ, as for any change of a class's properties.

Fields
------

A field is serialized as a property: it has a property id (its name, or its index in the schema), a position in the array layout, and the same filters, names and default values. By default only fields that opt in with an attribute are serialized, as System.Text.Json does without `IncludeFields`:

```csharp
public class Order
{
  [DataMember] private int _id;                    // opted in: serialized
  [DataMember] public string Customer;             // opted in
  public decimal Total;                            // left out by default (analyzer LSMP010)
  [NonSerialized, DataMember] public string Cache; // ignored: an ignore attribute wins
}

settings.StaticFilters = new IMsgPackPropertyIncludeStatically[] { new FilterNonSettable(GetOnlyProperties.All, NonPublicProperties.None, SerializedFields.Public), new FilterIgnoredAttribute(), new FilterStatic() };
```

- **`SerializedFields.Attributed`** (the default): the fields, public or not, with an attribute that opts them in, the same attributes as for [non-public properties](#non-public-properties): `[JsonInclude]`, `[JsonProperty]`, `[DataMember]`, `[Key]`, `[PropertyShape]`, Unity's `[SerializeField]` and any other attribute with "Include" in its name. This covers the classic `[DataContract]` class with private `[DataMember]` fields.
- **`SerializedFields.Public`**: every public instance field, and the attributed non-public ones. MessagePack-CSharp (contractless), Nerdbank.MessagePack, Json.NET, XmlSerializer and System.Text.Json with `IncludeFields` write public fields too; the presets `LsMsgPackPresets.MessagePackCSharp()` and `Nerdbank()` set this (see [Compatibility](Compatibility.md)).
- **`SerializedFields.All`**: every instance field, private, protected and internal ones too, also those of base classes.
- **`SerializedFields.None`**: no fields (except the framework structs below).
- Without a `FilterNonSettable` in the static filters, the attributed fields are serialized.
- Never: static and const fields (the data can't set shared state, see [security](security.md#what-else-to-keep-in-mind)), fields the compiler generates (the backing fields of auto-properties and events, the fields of VB's `Static` locals), fixed-size buffers, fields of pointer and ref struct types, and the fields of the framework's classes. A field with an ignore attribute is left out, as a property (`FilterIgnoredAttribute`); the default filter and `LikeNewtonsoft` also leave out `[NonSerialized]` fields.
- **Order**: the fields come after the properties. With `PropertyOrder.Reflection` (the default) all properties come first, then the fields; with `Declaration`, `Explicit` and `TypeThenDeclaration` the properties of each class come before its fields (base classes first), because .NET keeps no order between a class's properties and fields. `Alphabetical` sorts them together. So adding fields to a class keeps the positions of the data written before. A member hides a member of the same name in a base class, field or property.
- **Readonly fields** are serialized as properties without a setter ([computed and get-only properties](#computed-and-get-only-properties), `GetOnlyProperties`): written, read through a [constructor](#immutable-classes) that takes them, filled when they hold a collection with Add, and otherwise skipped when read. The serializers never change a readonly field behind the type's back.
- **Constructors**: a constructor's parameters are bound to the public fields of the same name and type too, whatever the mode, as to properties ([immutable classes](#immutable-classes)).
- A serialized field of a type the serializers never write (`Type`, `MemberInfo`, a delegate) makes writing throw, as a settable property of that type does: leave it out with an ignore attribute (a readonly one is left out, as a computed property).
- Both serializers read the same fields with the same settings, and the [source generator](SourceGenerator.md) covers them (`LsMsgPackFields` tells it, and the [analyzers](Analyzers.md#which-fields-are-written), the mode). Field access is compiled as property access is, so fields are as fast as properties. Which fields are serialized is decided once per type and filter array: no cost per object.
- **Security**: with `All`, the data can set any field of the classes it's read into, including state the class keeps to itself. Use it for classes made for serialization.

**Framework structs with public fields**: `System.Numerics.Vector2`, `Vector3`, `Vector4`, `Quaternion`, `Plane`, `Matrix3x2` and `Matrix4x4` keep their state in public fields. They are always written by those fields, whatever `SerializedFields` says, and read by setting them: a `Vector3` is `[x, y, z]` in the array layout (MessagePack-CSharp's bytes) and `{"X": x, "Y": y, "Z": z}` in maps. Their computed properties (`Matrix4x4.Translation`) are not written. This holds for any framework struct whose state is public fields and that has no settable properties, and for Unity's (`UnityEngine.Vector3`, `Quaternion`, `Color`...: see [Unity](Unity.md)).

Readers need the same setting. A reader without it skips these fields with the indexed schema or the map layout; in the array layout without the schema the positions differ, as for any change of a class's properties.

Choosing your settings
----------------------

- **Only LsMsgPack (or LsMsgPackDebug) on both sides** (your own client and server, files, caches, queues): keep the defaults. The indexed schema with `IfAmbiguous` type ids gives the smallest data and full polymorphism.
- **Other MsgPack implementations need to read the data**: set `UseIndexedSchema = false`. Keep `IfAmbiguous` if you have polymorphic properties (the others can ignore the `""` key), or use `Never` for fully plain maps.
- **Reading data from other implementations**: `UseIndexedSchema = false`. If the data contains polymorphic values without type ids, add a [signature resolver](#resolving-by-signature).
- **Class names may change, or you want shorter ids without a schema**: use `XmlRootAttributeTypeResolver` or a [custom type resolver](#custom-type-resolvers).
- **Web APIs**: the [web formatters](WebFormatters.md) handle this per request. `application/msgpack` is plain MsgPack for everyone (or a preset for another library), and `application/x-lsmsgpack` uses the schema between LsMsgPack or LsMsgPackDebug endpoints.
