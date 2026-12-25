using LsMsgPack;
using LsMsgPack.Meta;
using LsMsgPack.IO;
using System;
using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

namespace LsMsgPack
{
  /// <summary>
  /// Serializes .NET objects to MsgPack and back, without an intermediate item tree: the same data as LsMsgPack's MsgPackSerializer with the same settings (see <see cref="MsgPackOptions"/>).
  /// <para>Thread-safe. Create one per set of options and keep it: the plans per type are built once.</para>
  /// <para>Trimmed and NativeAOT apps: create it with the code of the source generator (<see cref="LsMsgPackSerializer(LsMsgPackContext, LsMsgPackOptions)"/>),
  /// the constructors without a context require unreferenced and dynamic code (the serializer then finds the members of the types by reflection and instantiates its generic code at runtime).</para>
  /// </summary>
  public sealed class LsMsgPackSerializer
  {
    internal const string RequiresUnreferencedCodeMessage = "Without generated code the serializer reads the properties and constructors of the types by reflection, trimming may remove them. Create it with the context of LsMsgPack's source generator (LsMsgPackSerializer(LsMsgPackContext, LsMsgPackOptions)).";
    internal const string RequiresDynamicCodeMessage = "Without generated code the serializer instantiates its generic code for the types at runtime, NativeAOT may not have it. Create it with the context of LsMsgPack's source generator (LsMsgPackSerializer(LsMsgPackContext, LsMsgPackOptions)).";

    private readonly Serializer _serializer;

    [RequiresUnreferencedCode(RequiresUnreferencedCodeMessage)]
    [RequiresDynamicCode(RequiresDynamicCodeMessage)]
    [DynamicDependency(nameof(Serializer.ReflectionInstantiations), typeof(Serializer))] // NativeAOT: the generic code for the classes (see there)
    public LsMsgPackSerializer() : this(new LsMsgPackOptions(), null) { }

    /// <param name="options">Copied, later changes do not apply</param>
    [RequiresUnreferencedCode(RequiresUnreferencedCodeMessage)]
    [RequiresDynamicCode(RequiresDynamicCodeMessage)]
    [DynamicDependency(nameof(Serializer.ReflectionInstantiations), typeof(Serializer))] // NativeAOT: the generic code for the classes (see there)
    public LsMsgPackSerializer(LsMsgPackOptions options) : this(options, null) { }

    /// <summary>
    /// A serializer with the default options and the code of LsMsgPack's source generator (see <see cref="LsMsgPackSerializer(LsMsgPackContext, LsMsgPackOptions)"/>).
    /// </summary>
    /// <param name="context">E.g. <c>AppMsgPackContext.Default</c></param>
    public LsMsgPackSerializer(LsMsgPackContext context) : this(new LsMsgPackOptions(), NotNull(context)) { }

    /// <summary>
    /// A serializer with the code of LsMsgPack's source generator: <paramref name="context"/> is asked first, then <see cref="LsMsgPackOptions.Contexts"/> (and the registered contexts, see <see cref="LsMsgPackOptions.UseRegisteredContexts"/>).
    /// <para>For trimmed and NativeAOT apps: the generated code keeps the classes of the context and creates the serializer's generic code for them.
    /// Classes it does not describe are still serialized by reflection (the same data), the generator names the ones to list (LSMP110, see docs/SourceGenerator.md).</para>
    /// </summary>
    /// <param name="context">E.g. <c>AppMsgPackContext.Default</c></param>
    /// <param name="options">Copied, later changes do not apply</param>
    public LsMsgPackSerializer(LsMsgPackContext context, LsMsgPackOptions options) : this(options, NotNull(context)) { }

    /// <param name="options">Copied</param>
    /// <param name="context">null for none: the public constructors without a context require unreferenced and dynamic code, callers of this one (the HTTP serializer) do the same</param>
    internal LsMsgPackSerializer(LsMsgPackOptions options, LsMsgPackContext context)
    {
      if (options is null)
        throw new ArgumentNullException(nameof(options));
      LsMsgPackOptions copy = options.Clone();
      if (context != null)
      {
        LsMsgPackContext[] contexts = new LsMsgPackContext[copy._contexts.Length + 1];
        contexts[0] = context;
        Array.Copy(copy._contexts, 0, contexts, 1, copy._contexts.Length);
        copy._contexts = contexts;
      }
      _serializer = new Serializer(copy);
    }

    /// <summary>
    /// The implementation, for the stream writer and reader.
    /// </summary>
    internal Serializer Implementation { get { return _serializer; } }

    private static LsMsgPackContext NotNull(LsMsgPackContext context)
    {
      if (context is null)
        throw new ArgumentNullException(nameof(context));
      return context;
    }

    /// <summary>
    /// Makes the types of the assembly known by their names, for type ids the reader cannot find by itself (see docs/schema.md: e.g. the implementations of an interface in another assembly, assigned to an object property).
    /// <para>The same as <see cref="MsgPackTypes.CacheAssemblyTypes(Assembly)"/> of LsMsgPack.Core (the type caches are shared with LsMsgPack).</para>
    /// </summary>
    public static void CacheAssemblyTypes(Assembly assembly)
    {
      MsgPackTypes.CacheAssemblyTypes(assembly);
    }

    /// <summary>
    /// Makes the types of the assembly of <paramref name="type"/> known by their names (see <see cref="CacheAssemblyTypes(Assembly)"/>).
    /// </summary>
    public static void CacheAssemblyTypes(Type type)
    {
      MsgPackTypes.CacheAssemblyTypes(type);
    }

    private static LsMsgPackSerializer _default;

    /// <summary>
    /// A serializer with the default options (without a context: it uses the registered ones, see <see cref="LsMsgPackOptions.UseRegisteredContexts"/>).
    /// </summary>
    public static LsMsgPackSerializer Default
    {
      [RequiresUnreferencedCode(RequiresUnreferencedCodeMessage)]
      [RequiresDynamicCode(RequiresDynamicCodeMessage)]
      [DynamicDependency(nameof(Serializer.ReflectionInstantiations), typeof(Serializer))] // NativeAOT: the generic code for the classes (see there)
      get { return _default ?? (_default = new LsMsgPackSerializer()); }
    }

    /// <summary>
    /// A copy of the options of this serializer.
    /// </summary>
    public LsMsgPackOptions Options
    {
      get { return _serializer.Options.Clone(); }
    }

    /// <summary>
    /// Makes the schema that values of the root type will refer to before the first one is written, and returns its id (e.g. to compare it with the schemas a client holds).
    /// With <see cref="MsgPackOptions.CompleteSchemas"/> it has every class the values can hold, so its id is known ahead; otherwise it starts without classes (the values add them).
    /// Does nothing when values of the root type were written already (their schema is kept).
    /// </summary>
    /// <param name="root">The declared type of the values (as the type argument of <see cref="Serialize{T}(T)"/>)</param>
    /// <exception cref="InvalidOperationException">Without <see cref="MsgPackOptions.WriteSchemaReference"/>, a <see cref="MsgPackOptions.SchemaStore"/> and the indexed schema: there is no schema to refer to</exception>
    public SchemaId PrepareSchema(Type root)
    {
      if (root is null)
        throw new ArgumentNullException(nameof(root));
      LsMsgPackOptions options = _serializer.Options;
      if (!options._useIndexedSchema || !options._writeSchemaReference || options._schemaStore is null)
        throw new InvalidOperationException($"Only schemas that are referred to are kept: set {nameof(MsgPackOptions.UseIndexedSchema)}, {nameof(MsgPackOptions.WriteSchemaReference)} and a {nameof(MsgPackOptions.SchemaStore)}.");
      return options._schemaStore.PrepareWriter(root, options);
    }

    #region Serialize

    public byte[] Serialize<T>(T value)
    {
      byte[] result;
      if (typeof(T).IsValueType && RootSlot<T>.IsPlainStruct) // a struct, in a slot instead of a box
        TypedWriter<T>.SerializeInSlot(_serializer, value, null, out result);
      else
        _serializer.Serialize(typeof(T), value, TypedWriter<T>.WriteOrNull, null, out result);
      return result;
    }

    public void Serialize<T>(T value, Stream target)
    {
      if (target is null)
        throw new ArgumentNullException(nameof(target));
      if (typeof(T).IsValueType && RootSlot<T>.IsPlainStruct)
        TypedWriter<T>.SerializeInSlot(_serializer, value, target, out byte[] unused);
      else
        _serializer.Serialize(typeof(T), value, TypedWriter<T>.WriteOrNull, target, out byte[] result);
    }

    /// <summary>
    /// Provided for generic flexibility, use the strongly typed <see cref="Serialize{T}(T)"/> where possible.
    /// </summary>
    /// <param name="assignedTo">The declared type the value is assigned to, a type id is only added when the value's type differs (depending on <see cref="MsgPackOptions.AddTypeIdOptions"/>). Null: the type of the value.</param>
    public byte[] Serialize(object value, Type assignedTo)
    {
      _serializer.Serialize(assignedTo ?? value?.GetType() ?? typeof(object), value, BoxedWriter, null, out byte[] result);
      return result;
    }

    public void Serialize(object value, Type assignedTo, Stream target)
    {
      if (target is null)
        throw new ArgumentNullException(nameof(target));
      _serializer.Serialize(assignedTo ?? value?.GetType() ?? typeof(object), value, BoxedWriter, target, out byte[] result);
    }

    /// <summary>
    /// Writes the payload to the stream asynchronously: <see cref="Serialize{T}(T, Stream)"/> for a stream that must not be written synchronously
    /// (an ASP.NET Core response body, a network stream, a file opened for asynchronous I/O).
    /// <para>The value is serialized into an array of the shared pool first, then written with one <c>WriteAsync</c>, so nothing is written when serializing fails.
    /// The stream is not flushed. A <see cref="MemoryStream"/> is written directly, without awaiting.</para>
    /// </summary>
    public Task SerializeAsync<T>(T value, Stream target, CancellationToken cancellationToken = default(CancellationToken))
    {
      if (target is null)
        throw new ArgumentNullException(nameof(target));
      if (cancellationToken.IsCancellationRequested)
        return Task.FromCanceled(cancellationToken);
      try
      {
        if (target.GetType() == typeof(MemoryStream)) // no I/O to wait for (not a derived class, which may refuse synchronous writes)
        {
          Serialize(value, target);
          return Task.CompletedTask;
        }
        PooledPayload payload = new PooledPayload();
        try
        {
          Serialize(value, payload);
        }
        catch
        {
          payload.Release();
          throw;
        }
        return payload.WriteToAsync(target, cancellationToken);
      }
      catch (Exception ex) // as an async method
      {
        return Task.FromException(ex);
      }
    }

    /// <inheritdoc cref="SerializeAsync{T}(T, Stream, CancellationToken)"/>
    /// <param name="assignedTo">The declared type the value is assigned to (see <see cref="Serialize(object, Type)"/>). Null: the type of the value.</param>
    public Task SerializeAsync(object value, Type assignedTo, Stream target, CancellationToken cancellationToken = default(CancellationToken))
    {
      if (target is null)
        throw new ArgumentNullException(nameof(target));
      if (cancellationToken.IsCancellationRequested)
        return Task.FromCanceled(cancellationToken);
      try
      {
        if (target.GetType() == typeof(MemoryStream))
        {
          Serialize(value, assignedTo, target);
          return Task.CompletedTask;
        }
        PooledPayload payload = new PooledPayload();
        try
        {
          Serialize(value, assignedTo, payload);
        }
        catch
        {
          payload.Release();
          throw;
        }
        return payload.WriteToAsync(target, cancellationToken);
      }
      catch (Exception ex)
      {
        return Task.FromException(ex);
      }
    }

    /// <summary>
    /// Writes the payload to <paramref name="target"/>, e.g. a <c>PipeWriter</c> or an <c>ArrayBufferWriter&lt;byte&gt;</c> that is reused: the bytes of <see cref="Serialize{T}(T)"/> without allocating them.
    /// <para>The payload is copied into the target when it is complete, so nothing is written when serializing fails. The target is not flushed.</para>
    /// </summary>
    public void Serialize<T>(T value, IBufferWriter<byte> target)
    {
      if (target is null)
        throw new ArgumentNullException(nameof(target));
      if (typeof(T).IsValueType && RootSlot<T>.IsPlainStruct)
        TypedWriter<T>.SerializeInSlot(_serializer, value, target);
      else
        _serializer.Serialize(typeof(T), value, TypedWriter<T>.WriteOrNull, target);
    }

    /// <inheritdoc cref="Serialize{T}(T, IBufferWriter{byte})"/>
    /// <param name="assignedTo">The declared type the value is assigned to (see <see cref="Serialize(object, Type)"/>). Null: the type of the value.</param>
    public void Serialize(object value, Type assignedTo, IBufferWriter<byte> target)
    {
      if (target is null)
        throw new ArgumentNullException(nameof(target));
      _serializer.Serialize(assignedTo ?? value?.GetType() ?? typeof(object), value, BoxedWriter, target);
    }

    // The writers of the root value (in WriteContext.Root), without a closure per call

    internal static readonly Action<Writing.WriteContext, LsMsgPack.Meta.FullPropertyInfo> BoxedWriter = (c, root) => c.Serializer.WriteRoot(c, root);

    internal static class TypedWriter<T>
    {
      internal static readonly Action<Writing.WriteContext, LsMsgPack.Meta.FullPropertyInfo> Write = (c, root) =>
      {
        object value = c.Root;
        if (value == null)
          c.W.Nil();
        else
        {
          Serializer.WriteRootEntry entry = c.Entry; // the entry of typeof(T), the declared type of root
          object kept = entry.Handler;
          Writing.ValueHandler<T> handler;
          if (kept != null) // no casts: in shared generic code each is a lookup and a walk over the base classes
            handler = Unsafe.As<Writing.ValueHandler<T>>(kept);
          else
            entry.Handler = handler = c.Serializer.Handler<T>(null);
          if (typeof(T).IsValueType && RootSlot<T>.IsPlainStruct) // a struct, in the slot of Serialize below
            handler.Write(c, Unsafe.As<RootSlot<T>>(value).Value, root);
          else
            handler.Write(c, typeof(T).IsValueType ? (T)value : Unsafe.As<object, T>(ref value), root); // value is the T of the public Serialize<T> (a nullable struct boxed)
        }
      };

      /// <summary>
      /// <see cref="Write"/>, or null for a class: the serializer finds the handler of the declared type itself (Serializer.WriteTyped), without the static field of a generic class.
      /// </summary>
      internal static Action<Writing.WriteContext, LsMsgPack.Meta.FullPropertyInfo> WriteOrNull
      {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get { return typeof(T).IsValueType ? Write : null; }
      }

      /// <summary>
      /// <see cref="Serializer.Serialize"/> of a struct root value (<see cref="RootSlot{T}.IsPlainStruct"/>) in a <see cref="RootSlot{T}"/> instead of a box.
      /// The callers test <see cref="RootSlot{T}.IsPlainStruct"/> themselves and call the serializer directly for the other types: a call less (in shared generic code each also looks up its type arguments).
      /// </summary>
      internal static void SerializeInSlot(Serializer serializer, in T value, Stream target, out byte[] result, IPayloadSink sink = null)
      {
        Serializer.WriteState state = serializer.RentState(); // the slot is kept in the state of the thread (a nested call has its own)
        RootSlot<T> slot = RootSlot<T>.Of(ref state.Slot);
        slot.Value = value;
        try
        {
          serializer.Serialize(state, typeof(T), slot, Write, target, out result, sink);
        }
        finally
        {
          slot.Clear();
        }
      }

      /// <summary>
      /// <see cref="SerializeInSlot(Serializer, in T, Stream, out byte[], IPayloadSink)"/> into an <see cref="IBufferWriter{T}"/>, through the sink of the thread's state.
      /// </summary>
      internal static void SerializeInSlot(Serializer serializer, in T value, IBufferWriter<byte> target)
      {
        Serializer.WriteState state = serializer.RentState();
        BufferSink sink = state.SinkFor(target);
        RootSlot<T> slot = RootSlot<T>.Of(ref state.Slot);
        slot.Value = value;
        try
        {
          serializer.Serialize(state, typeof(T), slot, Write, null, out byte[] unused, sink);
        }
        finally
        {
          slot.Clear();
          sink.Target = null;
        }
      }

      /// <summary>
      /// <see cref="Serializer.SerializeBody"/> of a struct value, as <see cref="SerializeInSlot(Serializer, in T, Stream, out byte[], IPayloadSink)"/>.
      /// </summary>
      internal static void SerializeBodyInSlot(Serializer serializer, Serializer.WriterHead head, in T value, int depth, IPayloadSink sink, int[] referencePrefix)
      {
        Serializer.WriteState state = serializer.RentState();
        RootSlot<T> slot = RootSlot<T>.Of(ref state.Slot);
        slot.Value = value;
        try
        {
          serializer.SerializeBody(state, head, typeof(T), slot, Write, depth, sink, referencePrefix);
        }
        finally
        {
          slot.Clear();
        }
      }
    }

    #endregion

    #region Deserialize

    public T Deserialize<T>(byte[] data)
    {
      if (data is null)
        throw new ArgumentNullException(nameof(data));
      if (typeof(T).IsValueType && RootSlot<T>.IsPlainStruct) // a struct is read into a slot instead of a box
        return RootSlot<T>.Take(_serializer.Deserialize(typeof(T), data, 0, data.Length, out int read, null, true));
      object result = _serializer.Deserialize(typeof(T), data, 0, data.Length, out int consumed);
      return result is null ? default(T) : (T)result;
    }

    /// <param name="offset">Where the data starts</param>
    /// <param name="count">The number of bytes of the data</param>
    public T Deserialize<T>(byte[] data, int offset, int count)
    {
      if (data is null)
        throw new ArgumentNullException(nameof(data));
      if (offset < 0 || count < 0 || data.Length - offset < count)
        throw new ArgumentOutOfRangeException(nameof(count));
      if (typeof(T).IsValueType && RootSlot<T>.IsPlainStruct)
        return RootSlot<T>.Take(_serializer.Deserialize(typeof(T), data, offset, offset + count, out int read, null, true));
      object result = _serializer.Deserialize(typeof(T), data, offset, offset + count, out int consumed);
      return result is null ? default(T) : (T)result;
    }

    /// <summary>
    /// Reads one value (with its schema) from the stream, the stream is left after it.
    /// </summary>
    public T Deserialize<T>(Stream source)
    {
      if (typeof(T).IsValueType && RootSlot<T>.IsPlainStruct)
        return RootSlot<T>.Take(Deserialize(typeof(T), source, null, true));
      object result = Deserialize(typeof(T), source);
      return result is null ? default(T) : (T)result;
    }

    /// <summary>
    /// Provided for generic flexibility, use the strongly typed <see cref="Deserialize{T}(byte[])"/> where possible.
    /// </summary>
    public object Deserialize(Type type, byte[] data)
    {
      if (data is null)
        throw new ArgumentNullException(nameof(data));
      return _serializer.Deserialize(type, data, 0, data.Length, out int consumed);
    }

    /// <param name="offset">Where the data starts</param>
    /// <param name="count">The number of bytes of the data</param>
    public object Deserialize(Type type, byte[] data, int offset, int count)
    {
      if (data is null)
        throw new ArgumentNullException(nameof(data));
      if (offset < 0 || count < 0 || data.Length - offset < count)
        throw new ArgumentOutOfRangeException(nameof(count));
      return _serializer.Deserialize(type, data, offset, offset + count, out int consumed);
    }

    public object Deserialize(Type type, Stream source)
    {
      return Deserialize(type, source, null);
    }

    /// <summary>
    /// Reads one value (with its schema) from the stream asynchronously: <see cref="Deserialize{T}(Stream)"/> for a stream that must not be read synchronously
    /// (an ASP.NET Core request body, a network stream, a file opened for asynchronous I/O).
    /// <para>It reads no further than the value, so the stream is left after it: the values that follow one another on a connection are read one call at a time.
    /// The bytes are read with <c>ReadAsync</c> into an array of the shared pool, then the value is read from memory. A <see cref="MemoryStream"/> is read without awaiting (in place when its array is exposed, otherwise from a copy).</para>
    /// <para>The stream must hold one payload as <see cref="Serialize{T}(T)"/> writes it. Values of unknown length (the escapes of a stream) are read by <see cref="Streaming.MsgPackStreamReader"/>.</para>
    /// </summary>
    public Task<T> DeserializeAsync<T>(Stream source, CancellationToken cancellationToken = default(CancellationToken))
    {
      if (source is null)
        throw new ArgumentNullException(nameof(source));
      if (cancellationToken.IsCancellationRequested)
        return Task.FromCanceled<T>(cancellationToken);
      if (source.GetType() != typeof(MemoryStream)) // a MemoryStream has no I/O to wait for (not a derived class, which may refuse synchronous reads)
        return DeserializeSlowAsync<T>(source, cancellationToken);
      try
      {
        return Task.FromResult(Deserialize<T>(source));
      }
      catch (Exception ex) // as an async method
      {
        return Task.FromException<T>(ex);
      }
    }

    /// <summary>
    /// <see cref="DeserializeAsync{T}(Stream, CancellationToken)"/> for a type known at runtime.
    /// </summary>
    public Task<object> DeserializeAsync(Type type, Stream source, CancellationToken cancellationToken = default(CancellationToken))
    {
      if (source is null)
        throw new ArgumentNullException(nameof(source));
      if (cancellationToken.IsCancellationRequested)
        return Task.FromCanceled<object>(cancellationToken);
      if (source.GetType() != typeof(MemoryStream))
        return DeserializeSlowAsync(type, source, cancellationToken);
      try
      {
        return Task.FromResult(Deserialize(type, source, null));
      }
      catch (Exception ex)
      {
        return Task.FromException<object>(ex);
      }
    }

    /// <summary>
    /// <see cref="DeserializeAsync{T}(Stream, CancellationToken)"/>, reporting what did not match between the data and the classes as <see cref="Deserialize{T}(Stream, out ReadDifferences)"/> does
    /// (an async method has no out parameters).
    /// </summary>
    /// <param name="differences">Called with the differences after the value is read, not called when the data matched the classes. When reading fails it is not called:
    /// the differences found until then are in the exception's <see cref="Exception.Data"/> (<see cref="ReadDifferences.ExceptionDataKey"/>). Null reads without reporting.</param>
    public Task<T> DeserializeAsync<T>(Stream source, Action<ReadDifferences> differences, CancellationToken cancellationToken = default(CancellationToken))
    {
      if (differences is null)
        return DeserializeAsync<T>(source, cancellationToken);
      if (source is null)
        throw new ArgumentNullException(nameof(source));
      if (cancellationToken.IsCancellationRequested)
        return Task.FromCanceled<T>(cancellationToken);
      if (source.GetType() != typeof(MemoryStream))
        return DeserializeReportingAsync<T>(source, differences, cancellationToken);
      try
      {
        T result = Deserialize<T>(source, out ReadDifferences found);
        if (found != null)
          differences(found);
        return Task.FromResult(result);
      }
      catch (Exception ex) // as an async method
      {
        return Task.FromException<T>(ex);
      }
    }

    /// <summary>
    /// <see cref="DeserializeAsync{T}(Stream, Action{ReadDifferences}, CancellationToken)"/> for a type known at runtime.
    /// </summary>
    public Task<object> DeserializeAsync(Type type, Stream source, Action<ReadDifferences> differences, CancellationToken cancellationToken = default(CancellationToken))
    {
      if (differences is null)
        return DeserializeAsync(type, source, cancellationToken);
      if (source is null)
        throw new ArgumentNullException(nameof(source));
      if (cancellationToken.IsCancellationRequested)
        return Task.FromCanceled<object>(cancellationToken);
      if (source.GetType() != typeof(MemoryStream))
        return DeserializeReportingAsync(type, source, differences, cancellationToken);
      try
      {
        object result = Deserialize(type, source, out ReadDifferences found);
        if (found != null)
          differences(found);
        return Task.FromResult(result);
      }
      catch (Exception ex)
      {
        return Task.FromException<object>(ex);
      }
    }

    /// <summary>
    /// Reads the data in place when it is in an array (as <see cref="Deserialize{T}(byte[], int, int)"/>), otherwise from a pooled copy (cleared afterwards). The objects read do not refer to the data.
    /// <para>There is no <c>ReadOnlySpan&lt;byte&gt;</c> overload: the reader works on arrays, so it would always copy. Pass the memory a span comes from (<c>array.AsMemory(offset, count)</c>, <c>memory.Slice(...)</c>).</para>
    /// </summary>
    public T Deserialize<T>(ReadOnlyMemory<byte> data)
    {
      if (typeof(T).IsValueType && RootSlot<T>.IsPlainStruct)
        return RootSlot<T>.Take(Deserialize(typeof(T), data, null, true));
      object result = Deserialize(typeof(T), data, null);
      return result is null ? default(T) : (T)result;
    }

    /// <summary>
    /// Reads the data in place when it is one segment of an array (e.g. a <c>PipeReader</c>'s buffer holding the whole payload), otherwise from a pooled copy (cleared afterwards). The objects read do not refer to the data.
    /// </summary>
    public T Deserialize<T>(in ReadOnlySequence<byte> data)
    {
      if (typeof(T).IsValueType && RootSlot<T>.IsPlainStruct)
        return RootSlot<T>.Take(Deserialize(typeof(T), data, null, true));
      object result = Deserialize(typeof(T), data, null);
      return result is null ? default(T) : (T)result;
    }

    /// <inheritdoc cref="Deserialize{T}(ReadOnlyMemory{byte})"/>
    public object Deserialize(Type type, ReadOnlyMemory<byte> data)
    {
      return Deserialize(type, data, null);
    }

    /// <inheritdoc cref="Deserialize{T}(in ReadOnlySequence{byte})"/>
    public object Deserialize(Type type, in ReadOnlySequence<byte> data)
    {
      return Deserialize(type, data, null);
    }

    /// <summary>
    /// Reads the data like <see cref="Deserialize{T}(byte[])"/>, and reports what did not match between the data and the classes: unknown properties, extra values,
    /// type ids that are not found and values that could not be read (errors, see <see cref="MsgPackOptions.ReadErrors"/>), counted per class and name.
    /// </summary>
    /// <param name="differences">Null when the data matched the classes. See <see cref="ReadDifferences.GenerateReport"/>.</param>
    public T Deserialize<T>(byte[] data, out ReadDifferences differences)
    {
      object result = Deserialize(typeof(T), data, out differences);
      return result is null ? default(T) : (T)result;
    }

    /// <inheritdoc cref="Deserialize{T}(byte[], out ReadDifferences)"/>
    public T Deserialize<T>(Stream source, out ReadDifferences differences)
    {
      object result = Deserialize(typeof(T), source, out differences);
      return result is null ? default(T) : (T)result;
    }

    /// <inheritdoc cref="Deserialize{T}(byte[], out ReadDifferences)"/>
    public object Deserialize(Type type, byte[] data, out ReadDifferences differences)
    {
      if (data is null)
        throw new ArgumentNullException(nameof(data));
      return Deserialize(type, data, 0, data.Length, out differences);
    }

    /// <inheritdoc cref="Deserialize{T}(byte[], out ReadDifferences)"/>
    /// <param name="offset">Where the data starts</param>
    /// <param name="count">The number of bytes of the data</param>
    public object Deserialize(Type type, byte[] data, int offset, int count, out ReadDifferences differences)
    {
      if (data is null)
        throw new ArgumentNullException(nameof(data));
      if (offset < 0 || count < 0 || data.Length - offset < count)
        throw new ArgumentOutOfRangeException(nameof(count));
      ReadDifferences found = new ReadDifferences(_serializer.Options);
      object result;
      try // ReadDifferences.Collect without the delegate (a closure per call)
      {
        result = found.Collected(_serializer.Deserialize(type, data, offset, offset + count, out int consumed, found));
      }
      catch (Exception ex) when (found.AttachTo(ex))
      {
        throw; // not reached, the filter attaches the differences and passes it on as it is
      }
      differences = found.IsEmpty ? null : found;
      return result;
    }

    /// <inheritdoc cref="Deserialize{T}(byte[], out ReadDifferences)"/>
    public object Deserialize(Type type, Stream source, out ReadDifferences differences)
    {
      ReadDifferences found = new ReadDifferences(_serializer.Options);
      object result;
      try // ReadDifferences.Collect without the delegate (a closure per call)
      {
        result = found.Collected(Deserialize(type, source, found));
      }
      catch (Exception ex) when (found.AttachTo(ex))
      {
        throw; // not reached, the filter attaches the differences and passes it on as it is
      }
      differences = found.IsEmpty ? null : found;
      return result;
    }

    /// <inheritdoc cref="Deserialize{T}(byte[], out ReadDifferences)"/>
    public T Deserialize<T>(ReadOnlyMemory<byte> data, out ReadDifferences differences)
    {
      object result = Deserialize(typeof(T), data, out differences);
      return result is null ? default(T) : (T)result;
    }

    /// <inheritdoc cref="Deserialize{T}(byte[], out ReadDifferences)"/>
    public T Deserialize<T>(in ReadOnlySequence<byte> data, out ReadDifferences differences)
    {
      object result = Deserialize(typeof(T), data, out differences);
      return result is null ? default(T) : (T)result;
    }

    /// <inheritdoc cref="Deserialize{T}(byte[], out ReadDifferences)"/>
    public object Deserialize(Type type, ReadOnlyMemory<byte> data, out ReadDifferences differences)
    {
      ReadDifferences found = new ReadDifferences(_serializer.Options);
      object result;
      try // ReadDifferences.Collect without the delegate (a closure per call)
      {
        result = found.Collected(Deserialize(type, data, found));
      }
      catch (Exception ex) when (found.AttachTo(ex))
      {
        throw; // not reached, the filter attaches the differences and passes it on as it is
      }
      differences = found.IsEmpty ? null : found;
      return result;
    }

    /// <inheritdoc cref="Deserialize{T}(byte[], out ReadDifferences)"/>
    public object Deserialize(Type type, in ReadOnlySequence<byte> data, out ReadDifferences differences)
    {
      ReadDifferences found = new ReadDifferences(_serializer.Options);
      object result;
      try // ReadDifferences.Collect without the delegate (a closure per call)
      {
        result = found.Collected(Deserialize(type, data, found));
      }
      catch (Exception ex) when (found.AttachTo(ex))
      {
        throw; // not reached, the filter attaches the differences and passes it on as it is
      }
      differences = found.IsEmpty ? null : found;
      return result;
    }

    /// <param name="intoSlot">A struct root value is returned in a slot (see <see cref="RootSlot{T}.Take"/>)</param>
    private object Deserialize(Type type, ReadOnlyMemory<byte> data, ReadDifferences differences, bool intoSlot = false)
    {
      if (MemoryMarshal.TryGetArray(data, out ArraySegment<byte> segment)) // read in place
        return _serializer.Deserialize(type, segment.Array, segment.Offset, segment.Offset + segment.Count, out int consumed, differences, intoSlot);
      return DeserializeCopy(type, data.Span, differences, intoSlot); // e.g. native memory
    }

    /// <param name="intoSlot">A struct root value is returned in a slot (see <see cref="RootSlot{T}.Take"/>)</param>
    private object Deserialize(Type type, in ReadOnlySequence<byte> data, ReadDifferences differences, bool intoSlot = false)
    {
      if (data.IsSingleSegment)
        return Deserialize(type, data.First, differences, intoSlot);
      return DeserializeCopy(type, data, differences, intoSlot);
    }

    /// <summary>
    /// Reads a copy of the data in an array of the shared pool. The reader copies everything it keeps (binary data, schemas, names), so nothing read refers to the array; it is cleared before it goes back, so the data does not linger in the pool.
    /// <para>From the span itself: wrapping the memory in a ReadOnlySequence first cost about 40 ns more per call (a state of 45 bytes, .NET 8).</para>
    /// </summary>
    private object DeserializeCopy(Type type, ReadOnlySpan<byte> data, ReadDifferences differences, bool intoSlot)
    {
      byte[] copy = ArrayPool<byte>.Shared.Rent(data.Length);
      try
      {
        data.CopyTo(copy);
        return _serializer.Deserialize(type, copy, 0, data.Length, out int consumed, differences, intoSlot);
      }
      finally
      {
        new Span<byte>(copy, 0, data.Length).Clear();
        ArrayPool<byte>.Shared.Return(copy);
      }
    }

    /// <inheritdoc cref="DeserializeCopy(Type, ReadOnlySpan{byte}, ReadDifferences, bool)"/>
    private object DeserializeCopy(Type type, in ReadOnlySequence<byte> data, ReadDifferences differences, bool intoSlot)
    {
      if (data.Length > int.MaxValue)
        throw new ArgumentOutOfRangeException(nameof(data), $"The data is {data.Length} bytes, more than an array can hold.");
      int length = (int)data.Length;
      byte[] copy = ArrayPool<byte>.Shared.Rent(length);
      try
      {
        data.CopyTo(copy);
        return _serializer.Deserialize(type, copy, 0, length, out int consumed, differences, intoSlot);
      }
      finally
      {
        new Span<byte>(copy, 0, length).Clear();
        ArrayPool<byte>.Shared.Return(copy);
      }
    }

    /// <param name="intoSlot">A struct root value is returned in a slot (see <see cref="RootSlot{T}.Take"/>)</param>
    private object Deserialize(Type type, Stream source, ReadDifferences differences, bool intoSlot = false)
    {
      if (source is null)
        throw new ArgumentNullException(nameof(source));

      if (source is MemoryStream memory)
      {
        if (memory.TryGetBuffer(out ArraySegment<byte> segment)) // read in place
        {
          int offset = segment.Offset + (int)memory.Position;
          object result = _serializer.Deserialize(type, segment.Array, offset, segment.Offset + (int)memory.Length, out int consumed, differences, intoSlot);
          memory.Position += consumed - offset;
          return result;
        }
        if (memory.CanSeek && memory.Length - memory.Position <= StreamPayload.CopiedWhole) // its array is not exposed (new MemoryStream(byte[])): the rest copied without scanning
        {
          long start = memory.Position;
          byte[] copy = StreamPayload.CopyRest(memory, out int length);
          try
          {
            object result = _serializer.Deserialize(type, copy, 0, length, out int consumed, differences, intoSlot);
            memory.Position = start + consumed;
            return result;
          }
          finally
          {
            StreamPayload.Return(copy, length);
          }
        }
      }

      StreamPayload payload = new StreamPayload(_serializer.Options);
      try
      {
        payload.ReadFrom(source);
        return _serializer.Deserialize(type, payload.Buffer, 0, payload.Length, out int end, differences, intoSlot);
      }
      finally
      {
        payload.Release();
      }
    }

    #region Populate

    /// <summary>
    /// Reads the data into an existing object instead of creating one (docs/Populate.md): the members the data has get their values (members holding an object or a collection
    /// as <see cref="MsgPackOptions.Populate"/> says), the others keep theirs. The data is read as the target's own class (as <c>Serialize(target)</c> writes it).
    /// A collection target is cleared and filled. Nil leaves the target as it is.
    /// </summary>
    /// <param name="target">A class with members (not one created by a constructor taking its values, nor one with a converter), or a collection with Add</param>
    /// <exception cref="ArgumentException">The target cannot be read into</exception>
    /// <exception cref="MsgPackException">The data holds another class than the target's (or one it derives from), or no object</exception>
    public void Populate<T>(byte[] data, T target) where T : class
    {
      if (data is null)
        throw new ArgumentNullException(nameof(data));
      PopulateArray(data, 0, data.Length, target, null, out int consumed);
    }

    /// <inheritdoc cref="Populate{T}(byte[], T)"/>
    /// <param name="offset">Where the data starts</param>
    /// <param name="count">The number of bytes of the data</param>
    public void Populate<T>(byte[] data, int offset, int count, T target) where T : class
    {
      if (data is null)
        throw new ArgumentNullException(nameof(data));
      if (offset < 0 || count < 0 || data.Length - offset < count)
        throw new ArgumentOutOfRangeException(nameof(count));
      PopulateArray(data, offset, offset + count, target, null, out int consumed);
    }

    /// <inheritdoc cref="Populate{T}(byte[], T)"/>
    /// <remarks>Read in place when the memory is an array's, otherwise from a pooled copy (cleared afterwards).</remarks>
    public void Populate<T>(ReadOnlyMemory<byte> data, T target) where T : class
    {
      PopulateMemory(data, target, null);
    }

    /// <inheritdoc cref="Populate{T}(byte[], T)"/>
    /// <remarks>Reads one value (with its schema) from the stream, the stream is left after it.</remarks>
    public void Populate<T>(Stream source, T target) where T : class
    {
      PopulateStream(source, target, null);
    }

    /// <inheritdoc cref="Populate{T}(byte[], T)"/>
    /// <param name="differences">Null when the data matched the classes. See <see cref="ReadDifferences.GenerateReport"/>.</param>
    public void Populate<T>(byte[] data, T target, out ReadDifferences differences) where T : class
    {
      if (data is null)
        throw new ArgumentNullException(nameof(data));
      differences = PopulateReporting(data, 0, data.Length, target);
    }

    /// <inheritdoc cref="Populate{T}(byte[], T, out ReadDifferences)"/>
    /// <param name="offset">Where the data starts</param>
    /// <param name="count">The number of bytes of the data</param>
    public void Populate<T>(byte[] data, int offset, int count, T target, out ReadDifferences differences) where T : class
    {
      if (data is null)
        throw new ArgumentNullException(nameof(data));
      if (offset < 0 || count < 0 || data.Length - offset < count)
        throw new ArgumentOutOfRangeException(nameof(count));
      differences = PopulateReporting(data, offset, offset + count, target);
    }

    /// <returns>Null when the data matched the classes</returns>
    private ReadDifferences PopulateReporting(byte[] buffer, int offset, int end, object target)
    {
      ReadDifferences found = new ReadDifferences(_serializer.Options);
      try // ReadDifferences.Collect without the delegate (a closure per call)
      {
        PopulateArray(buffer, offset, end, target, found, out int consumed);
        found.Collected(target);
      }
      catch (Exception ex) when (found.AttachTo(ex))
      {
        throw; // not reached, the filter attaches the differences and passes it on as it is
      }
      return found.IsEmpty ? null : found;
    }

    /// <summary>
    /// <see cref="Populate{T}(Stream, T)"/>, reading the stream asynchronously as <see cref="DeserializeAsync{T}(Stream, CancellationToken)"/> does: the payload is read with <c>ReadAsync</c>
    /// into an array of the shared pool, then into the target from memory (a <see cref="MemoryStream"/> without awaiting, in place when its array is exposed). The stream is left after the value.
    /// </summary>
    /// <exception cref="ArgumentException">The target cannot be read into (thrown before the stream is read)</exception>
    public Task PopulateAsync<T>(Stream source, T target, CancellationToken cancellationToken = default(CancellationToken)) where T : class
    {
      return PopulateAsync(source, target, null, cancellationToken);
    }

    /// <summary>
    /// <see cref="PopulateAsync{T}(Stream, T, CancellationToken)"/>, reporting what did not match between the data and the classes as <see cref="Populate{T}(Stream, T, out ReadDifferences)"/> does.
    /// </summary>
    /// <param name="differences">Called with the differences after the target is read, not called when the data matched the classes. When reading fails it is not called:
    /// the differences found until then are in the exception's <see cref="Exception.Data"/> (<see cref="ReadDifferences.ExceptionDataKey"/>). Null reads without reporting.</param>
    public Task PopulateAsync<T>(Stream source, T target, Action<ReadDifferences> differences, CancellationToken cancellationToken = default(CancellationToken)) where T : class
    {
      if (source is null)
        throw new ArgumentNullException(nameof(source));
      _serializer.PopulateTarget(target); // before the stream is read: the payload would be lost
      if (cancellationToken.IsCancellationRequested)
        return Task.FromCanceled(cancellationToken);
      if (source.GetType() != typeof(MemoryStream)) // as DeserializeAsync
        return PopulateSlowAsync(source, target, differences, cancellationToken);
      try
      {
        ReadDifferences found = null;
        if (differences is null)
          PopulateStream(source, target, null);
        else
          Populate(source, target, out found);
        if (found != null)
          differences(found);
        return Task.CompletedTask;
      }
      catch (Exception ex) // as an async method
      {
        return Task.FromException(ex);
      }
    }

    /// <inheritdoc cref="Populate{T}(byte[], T, out ReadDifferences)"/>
    public void Populate<T>(ReadOnlyMemory<byte> data, T target, out ReadDifferences differences) where T : class
    {
      ReadDifferences found = new ReadDifferences(_serializer.Options);
      try
      {
        PopulateMemory(data, target, found);
        found.Collected(target);
      }
      catch (Exception ex) when (found.AttachTo(ex))
      {
        throw; // not reached
      }
      differences = found.IsEmpty ? null : found;
    }

    /// <inheritdoc cref="Populate{T}(byte[], T, out ReadDifferences)"/>
    public void Populate<T>(Stream source, T target, out ReadDifferences differences) where T : class
    {
      ReadDifferences found = new ReadDifferences(_serializer.Options);
      try
      {
        PopulateStream(source, target, found);
        found.Collected(target);
      }
      catch (Exception ex) when (found.AttachTo(ex))
      {
        throw; // not reached
      }
      differences = found.IsEmpty ? null : found;
    }

    private void PopulateMemory(ReadOnlyMemory<byte> data, object target, ReadDifferences differences)
    {
      if (MemoryMarshal.TryGetArray(data, out ArraySegment<byte> segment)) // read in place
      {
        PopulateArray(segment.Array, segment.Offset, segment.Offset + segment.Count, target, differences, out int consumed);
        return;
      }
      byte[] copy = ArrayPool<byte>.Shared.Rent(data.Length);
      try
      {
        data.Span.CopyTo(copy);
        PopulateArray(copy, 0, data.Length, target, differences, out int consumed);
      }
      finally
      {
        new Span<byte>(copy, 0, data.Length).Clear();
        ArrayPool<byte>.Shared.Return(copy);
      }
    }

    private void PopulateStream(Stream source, object target, ReadDifferences differences)
    {
      if (source is null)
        throw new ArgumentNullException(nameof(source));
      if (source is MemoryStream memory)
      {
        if (memory.TryGetBuffer(out ArraySegment<byte> segment)) // read in place
        {
          int offset = segment.Offset + (int)memory.Position;
          PopulateArray(segment.Array, offset, segment.Offset + (int)memory.Length, target, differences, out int consumed);
          memory.Position += consumed - offset;
          return;
        }
        if (memory.CanSeek && memory.Length - memory.Position <= StreamPayload.CopiedWhole) // as Deserialize(Type, Stream, ...)
        {
          long start = memory.Position;
          byte[] copy = StreamPayload.CopyRest(memory, out int length);
          try
          {
            PopulateArray(copy, 0, length, target, differences, out int consumed);
            memory.Position = start + consumed;
            return;
          }
          finally
          {
            StreamPayload.Return(copy, length);
          }
        }
      }
      StreamPayload payload = new StreamPayload(_serializer.Options);
      try
      {
        payload.ReadFrom(source);
        PopulateArray(payload.Buffer, 0, payload.Length, target, differences, out int end);
      }
      finally
      {
        payload.Release();
      }
    }

    /// <summary>
    /// A collection is read as a new one and copied into the target (cleared first), an object is read into the target itself (ReadContext.Into).
    /// </summary>
    private void PopulateArray(byte[] buffer, int offset, int end, object target, ReadDifferences differences, out int consumed)
    {
      bool fill = _serializer.PopulateTarget(target);
      object result = _serializer.Deserialize(target.GetType(), buffer, offset, end, out consumed, differences, false, null, fill ? null : target);
      PopulatedRoot(target, result, fill);
    }

    /// <summary>
    /// The end of a root Populate (also the stream reader's PopulateObject): a collection target was read as a new one (<paramref name="fill"/>), which is copied into it (cleared first);
    /// an object was read into the target itself, which is what the read returns (nil: null, the target is left as it is).
    /// </summary>
    internal static void PopulatedRoot(object target, object result, bool fill)
    {
      if (result is null || ReferenceEquals(result, target))
        return;
      if (fill)
        GetOnlyCollection.Fill(target, result);
      else
        throw new MsgPackException($"The data cannot be read into the {target.GetType().Name}: its root value is another object (a reference).");
    }

    #endregion

    /// <summary>
    /// The value read once its payload has arrived: the bytes are read asynchronously, the value from memory (as <see cref="Streaming.MsgPackStreamReader.ReadObjectAsync{T}"/>).
    /// A struct's slot is taken in the same step as the read (the slot is the thread's).
    /// </summary>
    private async Task<T> DeserializeSlowAsync<T>(Stream source, CancellationToken cancellationToken)
    {
      StreamPayload payload = new StreamPayload(_serializer.Options);
      try
      {
        await payload.ReadFromAsync(source, cancellationToken).ConfigureAwait(false);
        if (typeof(T).IsValueType && RootSlot<T>.IsPlainStruct)
          return RootSlot<T>.Take(_serializer.Deserialize(typeof(T), payload.Buffer, 0, payload.Length, out int read, null, true));
        object result = _serializer.Deserialize(typeof(T), payload.Buffer, 0, payload.Length, out int end, null, false);
        return result is null ? default(T) : (T)result;
      }
      finally
      {
        payload.Release();
      }
    }

    /// <inheritdoc cref="DeserializeSlowAsync{T}(Stream, CancellationToken)"/>
    private async Task<object> DeserializeSlowAsync(Type type, Stream source, CancellationToken cancellationToken)
    {
      StreamPayload payload = new StreamPayload(_serializer.Options);
      try
      {
        await payload.ReadFromAsync(source, cancellationToken).ConfigureAwait(false);
        return _serializer.Deserialize(type, payload.Buffer, 0, payload.Length, out int end, null, false);
      }
      finally
      {
        payload.Release();
      }
    }

    /// <summary>
    /// <see cref="DeserializeSlowAsync{T}(Stream, CancellationToken)"/> with the differences: read boxed, as the synchronous reporting overloads (<see cref="ReadDifferences.Root"/> keeps the result).
    /// </summary>
    private async Task<T> DeserializeReportingAsync<T>(Stream source, Action<ReadDifferences> differences, CancellationToken cancellationToken)
    {
      object result = await DeserializeReportingAsync(typeof(T), source, differences, cancellationToken).ConfigureAwait(false);
      return result is null ? default(T) : (T)result;
    }

    private async Task<object> DeserializeReportingAsync(Type type, Stream source, Action<ReadDifferences> differences, CancellationToken cancellationToken)
    {
      object result;
      ReadDifferences found;
      StreamPayload payload = new StreamPayload(_serializer.Options);
      try
      {
        await payload.ReadFromAsync(source, cancellationToken).ConfigureAwait(false);
        result = Deserialize(type, payload.Buffer, 0, payload.Length, out found);
      }
      finally
      {
        payload.Release();
      }
      if (found != null)
        differences(found);
      return result;
    }

    /// <summary>
    /// <see cref="PopulateAsync{T}(Stream, T, Action{ReadDifferences}, CancellationToken)"/> once the payload has to be awaited.
    /// </summary>
    private async Task PopulateSlowAsync(Stream source, object target, Action<ReadDifferences> differences, CancellationToken cancellationToken)
    {
      ReadDifferences found = null;
      StreamPayload payload = new StreamPayload(_serializer.Options);
      try
      {
        await payload.ReadFromAsync(source, cancellationToken).ConfigureAwait(false);
        if (differences is null)
          PopulateArray(payload.Buffer, 0, payload.Length, target, null, out int end);
        else
          found = PopulateReporting(payload.Buffer, 0, payload.Length, target);
      }
      finally
      {
        payload.Release();
      }
      if (found != null)
        differences(found);
    }

    #endregion
  }
}
