using LsMsgPack;
using LsMsgPack.Compression;
using LsMsgPack.Meta;
using LsMsgPack.TypeResolving.Interfaces;
using LsMsgPack.TypeResolving.Types;
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;

namespace LsMsgPackDebug
{
  /// <summary>
  /// The main entry point, serialize and deserialize objects from here
  /// </summary>
  public static partial class MsgPackSerializer
  {
    /// <summary>
    /// Makes the types of the assembly known by their names, for type ids the reader cannot find by itself (the same as <see cref="MsgPackTypes.CacheAssemblyTypes(Assembly)"/>, shared with LsMsgPack).
    /// </summary>
    public static void CacheAssemblyTypes(Assembly assembly)
    {
      MsgPackTypes.CacheAssemblyTypes(assembly);
    }

    /// <summary>
    /// Makes the types of the assembly of <paramref name="type"/> known by their names (the same as <see cref="MsgPackTypes.CacheAssemblyTypes(Type)"/>).
    /// </summary>
    public static void CacheAssemblyTypes(Type type)
    {
      MsgPackTypes.CacheAssemblyTypes(type);
    }

    public static byte[] Serialize<T>(T item, bool dynamicallyCompact = true)
    {
      return Serialize<T>(item, new MsgPackSettings() { _dynamicallyCompact = dynamicallyCompact });
    }

    public static byte[] Serialize<T>(T item, MsgPackSettings settings)
    {
      MemoryStream ms = new MemoryStream();
      Serialize(item, ms, settings);
      return ms.ToArray();
    }

    public static void Serialize<T>(T item, Stream target, bool dynamicallyCompact = true)
    {
      Serialize<T>(item, target, new MsgPackSettings() { _dynamicallyCompact = dynamicallyCompact });
    }

    public static void Serialize<T>(T item, Stream target, MsgPackSettings settings)
    {
      Serialize(item, typeof(T), target, settings);
    }

    /// <summary>
    /// Provided for generic flexibility, use the strongly typed Serialize&lt;T&gt; to benefit from compile-time type safety.
    /// </summary>
    /// <param name="item">The object to serialize</param>
    /// <param name="assignedTo">The declared type the item is assigned to, a type id is only added when the item's actual type differs (depending on <see cref="MsgPackSettings.AddTypeIdOptions"/>)</param>
    /// <param name="settings"><see cref="MsgPackSettings"/></param>
    /// <returns>Bytes containing MsgPack formatted data</returns>
    public static byte[] Serialize(object item, Type assignedTo, MsgPackSettings settings)
    {
      MemoryStream ms = new MemoryStream();
      Serialize(item, assignedTo, ms, settings);
      return ms.ToArray();
    }

    /// <summary>
    /// Provided for generic flexibility, use the strongly typed Serialize&lt;T&gt; to benefit from compile-time type safety.
    /// </summary>
    /// <param name="item">The object to serialize</param>
    /// <param name="assignedTo">The declared type the item is assigned to, a type id is only added when the item's actual type differs (depending on <see cref="MsgPackSettings.AddTypeIdOptions"/>)</param>
    /// <param name="target">Stream to write the MsgPack formatted data to</param>
    /// <param name="settings"><see cref="MsgPackSettings"/></param>
    public static void Serialize(object item, Type assignedTo, Stream target, MsgPackSettings settings)
    {
      if (settings is null)
        settings = new MsgPackSettings();

      if (assignedTo is null)
        assignedTo = item?.GetType() ?? typeof(object);

      if (settings.UseIndexedSchema && !ReferenceEquals(item, null)) // null is serialized without a schema
      {
        if (settings._writeSchemaReference)
          SerializeWithSchemaReference(item, assignedTo, target, settings);
        else
          SerializeWithSchema(item, assignedTo, target, settings);
        return;
      }

      MsgPackItem packed = SerializeObject(item, settings, new FullPropertyInfo(assignedTo));
      ByteWriter buffer = new ByteWriter();
      packed.WriteTo(buffer);
      WriteBody(buffer, target, settings);
    }

    public static MsgPackItem SerializeObject(object item, bool dynamicallyCompact = true)
    {
      return SerializeObject(item, new MsgPackSettings() { _dynamicallyCompact = dynamicallyCompact });
    }

    private static void SerializeWithSchema(object item, Type assignedTo, Stream target, MsgPackSettings settings)
    {
      IndexedSchemaTypeResolver resolver = new IndexedSchemaTypeResolver();
      MsgPackSettings schemaSettings = WithSchema(settings, resolver);

      MsgPackItem packed = SerializeObject(item, schemaSettings, new FullPropertyInfo(assignedTo));
      ByteWriter buffer = new ByteWriter();
      packed.WriteTo(buffer); // Fills the schema, so this needs to be done before packing the schema

      byte[] schema = resolver.Pack(settings, assignedTo, settings);
      target.Write(schema, 0, schema.Length);
      WriteBody(buffer, target, settings);
    }

    /// <summary>
    /// The schema is kept in the <see cref="MsgPackSettings.SchemaStore"/> (per root type) and only referred to by its id (see <see cref="SchemaStore"/>).
    /// <para>The session of the root type is shared by all calls. When a call needs something the session does not have yet, it is repeated with a grown copy that replaces the session (a new schema id).</para>
    /// </summary>
    private static void SerializeWithSchemaReference(object item, Type assignedTo, Stream target, MsgPackSettings settings)
    {
      SchemaStore store = settings._schemaStore;
      if (store is null)
        throw new MsgPackException($"{nameof(MsgPackSettings)}.{nameof(MsgPackSettings.WriteSchemaReference)} needs a {nameof(MsgPackSettings)}.{nameof(MsgPackSettings.SchemaStore)} to keep the schema in.");

      FullPropertyInfo root = new FullPropertyInfo(assignedTo);
      SchemaSession session;
      MsgPackItem packed;
      CallbackReplay outer = _replay;
      CallbackReplay replay = new CallbackReplay(); // a repeated attempt calls the callbacks once per object
      _replay = replay;
      try
      {
        packed = store.RunWriter(assignedTo, settings, (s, schemaSettings) =>
        {
          replay.Repeat();
          return SerializeRoot(item, schemaSettings, root);
        }, out session);
      }
      finally
      {
        _replay = outer;
      }

      ByteWriter buffer = new ByteWriter();
      packed.WriteTo(buffer);
      target.Write(session.Reference, 0, session.Reference.Length);
      WriteBody(buffer, target, settings);
    }

    /// <summary>
    /// Writes the body, compressed with <see cref="MsgPackOptions.Compression"/> when it is set and that makes it shorter.
    /// </summary>
    private static void WriteBody(ByteWriter body, Stream target, MsgPackSettings settings)
    {
      MsgPackCompression compression = settings._compression;
      byte[] compressed = compression is null ? null : CompressedBody.Compress(compression, body.Written, settings);
      if (compressed is null)
        body.CopyTo(target);
      else
        target.Write(compressed, 0, compressed.Length);
    }

    /// <summary>
    /// Reads the body as plain values (a compressed body is decompressed by its item: <see cref="MpCompressed"/>, <see cref="MpCompressedBlocks"/>).
    /// </summary>
    /// <param name="length">See <see cref="BodyLength"/>; the decompressed length for a compressed body</param>
    private static object UnpackBody(Stream stream, MsgPackSettings settings, out long length)
    {
      length = BodyLength(stream);
      MsgPackItem item = MsgPackItem.Unpack(stream, settings);
      MpError error = item as MpError;
      if (!(error is null)) // the item tree keeps errors as items (for debuggers, also with ContinueProcessingOnBreakingError off): a serializer throws where the data broke
        throw error.ToException();
      IMpCompressed compressed = item as IMpCompressed;
      if (compressed != null)
        length = compressed.Decompressed.Length;
      return item.UnpackedValue;
    }


    /// <summary>
    /// Returns a copy of the settings using the given schema, the original settings are not modified so they can safely be shared between threads.
    /// </summary>
    private static MsgPackSettings WithSchema(MsgPackSettings settings, IndexedSchemaTypeResolver resolver)
    {
      MsgPackSettings schemaSettings = settings.Clone();
      SchemaSession.GetSchemaResolvers(settings, resolver, out schemaSettings._typeResolvers, out schemaSettings._propertyNameResolvers);

      // These settings (and resolver) are only used for this session, so the property ids can be cached for all instances of the same type
      schemaSettings._serializedPropsCache = new Dictionary<Type, FullPropertyInfo[]>();
      schemaSettings._staticPropsCache = new Dictionary<Type, FullPropertyInfo[]>();

      return schemaSettings;
    }

    public static T Deserialize<T>(byte[] source)
    {
      return Deserialize<T>(source, new MsgPackSettings());
    }

    public static T Deserialize<T>(byte[] source, MsgPackSettings settings)
    {
      using (MemoryStream ms = new MemoryStream(source))
      {
        return Deserialize<T>(ms, settings);
      }
    }

    public static T Deserialize<T>(Stream stream)
    {
      return Deserialize<T>(stream, new MsgPackSettings());
    }

    public static T Deserialize<T>(Stream stream, MsgPackSettings settings)
    {
      object result = Deserialize(typeof(T), stream, settings);
      if (result is null)
        return default;
      return (T)result;
    }

    /// <summary>
    /// Provided for generic flexibility, use the strongly typed Deserialize&lt;T&gt; to benefit from compile-time type safety.
    /// </summary>
    /// <param name="tType">Type of the object to be deserialized</param>
    /// <param name="source">Bytes containing MsgPack formatted data</param>
    /// <returns>The deserialized object</returns>
    public static object Deserialize(Type tType, byte[] source)
    {
      return Deserialize(tType, source, new MsgPackSettings());
    }

    /// <summary>
    /// Provided for generic flexibility, use the strongly typed Deserialize&lt;T&gt; to benefit from compile-time type safety.
    /// </summary>
    /// <param name="tType">Type of the object to be deserialized</param>
    /// <param name="source">Bytes containing MsgPack formatted data</param>
    /// <param name="settings"><see cref="MsgPackSettings"/></param>
    /// <returns>The deserialized object</returns>
    public static object Deserialize(Type tType, byte[] source, MsgPackSettings settings)
    {
      using (MemoryStream ms = new MemoryStream(source))
      {
        return Deserialize(tType, ms, settings);
      }
    }

    /// <summary>
    /// Provided for generic flexibility, use the strongly typed Deserialize&lt;T&gt; to benefit from compile-time type safety.
    /// </summary>
    /// <param name="tType">Type of the object to be deserialized</param>
    /// <param name="stream">Stream of bytes containing MsgPack formatted data</param>
    /// <returns>The deserialized object</returns>
    public static object Deserialize(Type tType, Stream stream)
    {
      return Deserialize(tType, stream, new MsgPackSettings());
    }

    /// <summary>
    /// Provided for generic flexibility, use the strongly typed Deserialize&lt;T&gt; to benefit from compile-time type safety.
    /// </summary>
    /// <param name="tType">Type of the object to be deserialized</param>
    /// <param name="stream">Stream of bytes containing MsgPack formatted data</param>
    /// <param name="settings"><see cref="MsgPackSettings"/></param>
    /// <returns>The deserialized object</returns>
    public static object Deserialize(Type tType, Stream stream, MsgPackSettings settings)
    {
      return Read(tType, stream, settings, null);
    }

    /// <param name="into">An existing object or collection the root value is read into (Populate), null to create it</param>
    private static object Read(Type tType, Stream stream, MsgPackSettings settings, object into)
    {
      if (settings is null)
        settings = new MsgPackSettings();
      if (settings._differences is null && settings._readErrors != ReadErrorHandling.FailFast)
        return ReadCollecting(tType, stream, settings, into, out ReadDifferences unused); // the errors are skipped and collected (with the differences)

      // The names in the data (type ids, the schema) are resolved in the cached assemblies: the ones of the types the root type reaches (the T of List<T>...)
      CacheAssemblyTypes(tType);
      TypeResolver.CacheReachableAssemblies(tType);

      if (settings.UseIndexedSchema)
        return DeserializeWithSchema(tType, stream, settings, into);

      object value = UnpackBody(stream, settings, out long length);
      return ConvertDeserializeValue(value, tType, settings, null, length, into);
    }

    /// <summary>
    /// Reads the data like <see cref="Deserialize{T}(byte[], MsgPackSettings)"/>, and reports what did not match between the data and the classes: unknown properties, extra values,
    /// type ids that are not found and values that could not be read (errors, see <see cref="MsgPackOptions.ReadErrors"/>), counted per class and name.
    /// </summary>
    /// <param name="differences">Null when the data matched the classes. See <see cref="ReadDifferences.GenerateReport"/>.</param>
    public static T Deserialize<T>(byte[] source, MsgPackSettings settings, out ReadDifferences differences)
    {
      using (MemoryStream ms = new MemoryStream(source))
      {
        return Deserialize<T>(ms, settings, out differences);
      }
    }

    /// <inheritdoc cref="Deserialize{T}(byte[], MsgPackSettings, out ReadDifferences)"/>
    public static T Deserialize<T>(Stream stream, MsgPackSettings settings, out ReadDifferences differences)
    {
      object result = Deserialize(typeof(T), stream, settings, out differences);
      if (result is null)
        return default;
      return (T)result;
    }

    /// <inheritdoc cref="Deserialize{T}(byte[], MsgPackSettings, out ReadDifferences)"/>
    public static object Deserialize(Type tType, byte[] source, MsgPackSettings settings, out ReadDifferences differences)
    {
      using (MemoryStream ms = new MemoryStream(source))
      {
        return Deserialize(tType, ms, settings, out differences);
      }
    }

    /// <inheritdoc cref="Deserialize{T}(byte[], MsgPackSettings, out ReadDifferences)"/>
    public static object Deserialize(Type tType, Stream stream, MsgPackSettings settings, out ReadDifferences differences)
    {
      return ReadCollecting(tType, stream, settings, null, out differences);
    }

    private static object ReadCollecting(Type tType, Stream stream, MsgPackSettings settings, object into, out ReadDifferences differences)
    {
      if (settings is null)
        settings = new MsgPackSettings();

      ReadDifferences found = new ReadDifferences(settings);
      MsgPackSettings callSettings = (MsgPackSettings)settings.WithDifferences(found); // settings are shared by threads, the differences belong to this call
      try
      {
        object result = ReadDifferences.Collect(found, () => Read(tType, stream, callSettings, into));
        differences = found.IsEmpty ? null : found;
        return result;
      }
      finally
      {
        settings.FileContainsErrors |= callSettings.FileContainsErrors;
      }
    }

    /// <summary>
    /// Reads the data into an existing object instead of creating one (docs/Populate.md): the members the data has get their values (members holding an object or collection
    /// as <see cref="MsgPackOptions.Populate"/> says), the others keep theirs. A collection is cleared and filled. Nil leaves the target as it is.
    /// </summary>
    /// <param name="target">A class with members (not one created by a constructor taking its values, nor one with a converter), or a collection with Add</param>
    /// <exception cref="ArgumentException">The target cannot be read into</exception>
    /// <exception cref="MsgPackException">The data holds another class than the target's (or one it derives from), or no object</exception>
    public static void Populate<T>(byte[] source, T target) where T : class
    {
      Populate(source, target, new MsgPackSettings());
    }

    /// <inheritdoc cref="Populate{T}(byte[], T)"/>
    public static void Populate<T>(byte[] source, T target, MsgPackSettings settings) where T : class
    {
      using (MemoryStream ms = new MemoryStream(source))
      {
        Populate(ms, target, settings);
      }
    }

    /// <inheritdoc cref="Populate{T}(byte[], T)"/>
    public static void Populate<T>(Stream stream, T target, MsgPackSettings settings) where T : class
    {
      if (settings is null)
        settings = new MsgPackSettings();
      Population.ThrowIfNotPopulatable(target, settings);
      Read(typeof(T), stream, settings, target);
    }

    /// <inheritdoc cref="Populate{T}(byte[], T)"/>
    /// <param name="differences">Null when the data matched the classes. See <see cref="ReadDifferences.GenerateReport"/>.</param>
    public static void Populate<T>(byte[] source, T target, MsgPackSettings settings, out ReadDifferences differences) where T : class
    {
      using (MemoryStream ms = new MemoryStream(source))
      {
        Populate(ms, target, settings, out differences);
      }
    }

    /// <inheritdoc cref="Populate{T}(byte[], T, MsgPackSettings, out ReadDifferences)"/>
    public static void Populate<T>(Stream stream, T target, MsgPackSettings settings, out ReadDifferences differences) where T : class
    {
      if (settings is null)
        settings = new MsgPackSettings();
      Population.ThrowIfNotPopulatable(target, settings);
      ReadCollecting(typeof(T), stream, settings, target, out differences);
    }

    private static object DeserializeWithSchema(Type tType, Stream stream, MsgPackSettings settings, object into)
    {

      int first = stream.ReadByte();
      if (first < 0)
        throw new MsgPackException("Unexpected end of data.", 0, MsgPackTypeId.NeverUsed);
      if (first == (int)MsgPackTypeId.MpNull) // null is serialized without a schema
        return null;

      SchemaStore store = settings._schemaStore;
      if (first == (int)MsgPackTypeId.MpFExt16)
      {
        SchemaId id = ReadSchemaReference(stream, first);
        if (store is null)
          throw new MsgPackException($"The data refers to the cached schema {id}, reading it needs a {nameof(MsgPackSettings)}.{nameof(MsgPackSettings.SchemaStore)} that holds the schema.");
        return DeserializeWithStoredSchema(tType, stream, settings, store.GetById(id), null, into);
      }

      if (!SchemaBytes.IsMap(first))
        throw SchemaBytes.NotASchema(first);

      byte[] raw = SchemaBytes.ReadRaw(stream, first, settings);
      SchemaStore.Entry cached = store?.GetInline(raw);
      if (cached != null)
        return DeserializeWithStoredSchema(tType, stream, settings, cached, settings, into);

      IndexedSchemaTypeResolver resolver = IndexedSchemaTypeResolver.FromBytes(raw, settings, settings);

      MsgPackSettings schemaSettings = WithSchema(settings, resolver);
      try
      {
        SerializationRules.BindReaderTypes(tType, schemaSettings);
        object value = UnpackBody(stream, schemaSettings, out long length);
        return ConvertDeserializeValue(value, tType, schemaSettings, null, length, into);
      }
      finally
      {
        settings.FileContainsErrors |= schemaSettings.FileContainsErrors;
      }
    }

    /// <summary>
    /// The bytes from the value's start to the end of the data (the copies of kept values may add about that much, see References.ReferenceResolver.Expand), -1 when the stream does not know its length.
    /// </summary>
    private static long BodyLength(Stream stream)
    {
      return stream.CanSeek ? stream.Length - stream.Position : -1;
    }

    /// <exception cref="MsgPackException">When the extension is not a schema reference</exception>
    private static SchemaId ReadSchemaReference(Stream stream, int first)
    {
      byte[] reference = new byte[SchemaStore.ReferenceLength];
      reference[0] = (byte)first;
      int offset = 1;
      while (offset < reference.Length) // Stream.Read may return fewer bytes than asked (network streams)
      {
        int read = stream.Read(reference, offset, reference.Length - offset);
        if (read <= 0)
          throw new MsgPackException("Unexpected end of data while reading the schema reference.", 0, MsgPackTypeId.MpFExt16);
        offset += read;
      }

      if (unchecked((sbyte)reference[1]) != SchemaStore.ReferenceExtensionType)
        throw new MsgPackException($"Expected the data to start with an indexed schema (a map) or a reference to one (extension type {SchemaStore.ReferenceExtensionType}) but found extension type {unchecked((sbyte)reference[1])}. Was it serialized with {nameof(MsgPackSettings)}.{nameof(MsgPackSettings.UseIndexedSchema)} = false?", 0, MsgPackTypeId.MpFExt16);

      return new SchemaId(reference, 2);
    }

    /// <summary>
    /// Reads the body with the session of a schema kept in the <see cref="SchemaStore"/>, shared by all calls that read the same schema (with settings of the same <see cref="SchemaStore.SessionKey"/>).
    /// <para>When the conversion needs something the session does not have yet (e.g. a type that was not read before), it is repeated with a grown copy that replaces the session.</para>
    /// </summary>
    /// <param name="lengthSettings">The byte order the schema bytes were read with, null for the one of the specification (see <see cref="IndexedSchemaTypeResolver.FromBytes"/>)</param>
    private static object DeserializeWithStoredSchema(Type tType, Stream stream, MsgPackSettings settings, SchemaStore.Entry schema, MsgPackSettings lengthSettings, object into)
    {
      object value = UnpackBody(stream, settings, out long length);

      return schema.RunReader(settings, lengthSettings, (s, schemaSettings) =>
      {
        schemaSettings._differences?.Reset(); // the work is repeated when the shared session has to grow
        SerializationRules.BindReaderTypes(tType, schemaSettings);
        return ConvertDeserializeValue(value, tType, schemaSettings, null, length, into);
      });
    }
  }
}
