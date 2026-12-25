using LsMsgPack;
using LsMsgPack.Generated;
using LsMsgPack.Meta;
using LsMsgPack.TypeResolving.Filters;
using LsMsgPack.TypeResolving.Interfaces;
using LsMsgPack.IO;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;

namespace LsMsgPack.Writing
{
  /// <summary>
  /// How the properties of a type are written: in the order of LsMsgPack (FullPropertyInfo), each through a typed getter.
  /// <para>Two plans per type: one with the property ids of the names mode, one for the indexed schema (where the id of a property is its position).</para>
  /// </summary>
  internal sealed class ObjectPlan
  {
    internal readonly Type Type;
    internal readonly PropWriter[] Props;

    /// <summary>
    /// The properties as LsMsgPack sees them without a session (names mode), or the statically included ones (schema, their ids are resolved per call).
    /// </summary>
    internal readonly FullPropertyInfo[] Infos;

    /// <summary>
    /// Names mode: the encoded property ids.
    /// </summary>
    internal readonly byte[][] NameKeys;

    /// <summary>
    /// Inline schema: the encoded positions.
    /// </summary>
    internal readonly byte[][] IndexKeys;

    internal readonly SchemaTypeInfo Schema;

    /// <summary>
    /// The writer of the source generator (see LsMsgPackContext), or one compiled at runtime (<see cref="CompiledWriter"/>), and how it fits these options (with the code: <see cref="GeneratedWritePlan.Code"/>);
    /// null when there is none or it is not used: the <see cref="Props"/> write the values. A compiled writer is set once (<see cref="Compile"/>): read it once per object.
    /// </summary>
    internal GeneratedWritePlan GeneratedPlan;

    /// <summary>
    /// The objects still to write before the writer is compiled (<see cref="Serializer.CompileWritersAfter"/>), 0 when it is not (any more). Not exact with several threads, which is all right
    /// (two threads reaching 0 at once both compile, the last writer is kept).
    /// </summary>
    private int _untilCompiled;

    /// <summary>
    /// A struct whose properties are all read by reference (<see cref="RefPropWriter{T}"/>): <see cref="WriteStruct{T}"/> writes it without a box (with its generated code, <see cref="GeneratedStructCode{T}"/>, when there is a <see cref="GeneratedPlan"/>).
    /// </summary>
    internal readonly bool ByRef;

    /// <summary>
    /// The options' layout is <see cref="ObjectLayout.Array"/>, and <see cref="MsgPackOptions.TrimTrailingNulls"/> (a plan is per serializer): one load per object instead of three (c.Serializer.Options._objectLayout).
    /// </summary>
    private readonly bool _array, _trim;

    /// <summary>
    /// <see cref="IdMode.Session"/>: the ids of the frozen session used last (see <see cref="WriteContext.BeginObject"/>).
    /// </summary>
    internal volatile SessionIds LastSession;

    /// <summary>
    /// The ids <see cref="LastSession"/> replaced: two root types written in turn with this class below both swap them, more go to the table (<see cref="KnownSession"/>).
    /// </summary>
    internal volatile SessionIds PreviousSession;

    /// <summary>
    /// The ids per frozen session's settings, made when a second session shows up (a class below several root types is written with the session of each, any number of them): <see cref="LastSession"/> is the one used last.
    /// Weak, so the sessions a grown one replaced can go; a lookup takes no lock and allocates nothing.
    /// </summary>
    private ConditionalWeakTable<MsgPackOptions, SessionIds> _sessionTable;

    /// <returns>The ids kept for the session's settings, null when there are none</returns>
    internal SessionIds KnownSession(MsgPackOptions settings)
    {
      ConditionalWeakTable<MsgPackOptions, SessionIds> table = Volatile.Read(ref _sessionTable);
      return table != null && table.TryGetValue(settings, out SessionIds known) ? known : null;
    }

    /// <summary>
    /// Keeps <paramref name="ids"/> (and <paramref name="previous"/>, the last ones until now) in the table, made by the first caller.
    /// </summary>
    /// <returns><paramref name="ids"/>, or the ids another thread kept for the same session first</returns>
    internal SessionIds KeepSession(SessionIds previous, SessionIds ids)
    {
      ConditionalWeakTable<MsgPackOptions, SessionIds> table = Volatile.Read(ref _sessionTable);
      if (table is null)
      {
        ConditionalWeakTable<MsgPackOptions, SessionIds> made = new ConditionalWeakTable<MsgPackOptions, SessionIds>();
        table = Interlocked.CompareExchange(ref _sessionTable, made, null) ?? made;
      }
      table.GetValue(previous.Settings, s => previous); // (in a method of its own: the closure is made where the method starts)
      return table.GetValue(ids.Settings, s => ids);
    }

    internal sealed class SessionIds
    {
      internal readonly MsgPackOptions Settings;
      internal readonly FullPropertyInfo[] Infos;
      internal readonly byte[][] Keys;

      internal SessionIds(MsgPackOptions settings, FullPropertyInfo[] infos, byte[][] keys)
      {
        Settings = settings;
        Infos = infos;
        Keys = keys;
      }
    }

    internal ObjectPlan(Serializer serializer, Type type, bool names)
    {
      Type = type;
      SerializationRules.ThrowIfUnsupportedFrameworkType(type);
      serializer.ThrowIfTrimmed(type);
      LsMsgPackOptions options = serializer.Options;
      _array = options._objectLayout == ObjectLayout.Array;
      _trim = options._trimTrailingNulls;
      Infos = PropertiesOf(serializer, type, names);

      Props = new PropWriter[Infos.Length];
      for (int t = 0; t < Infos.Length; t++)
        Props[t] = PropWriter.Create(serializer, Infos[t]);

      GeneratedPlan = serializer.GeneratedWritePlan(serializer.GeneratedCode(type), Infos, Props);
      if (type.IsValueType)
      {
        bool byRef = true;
        for (int t = Props.Length - 1; t >= 0; t--)
          byRef &= Props[t].ByRef; // a struct declares all its properties: each is a RefPropWriter of this type
        ByRef = byRef;
      }

      if (names)
      {
        NameKeys = new byte[Infos.Length][];
        for (int t = 0; t < Infos.Length; t++)
          NameKeys[t] = serializer.EncodeKey(Infos[t].PropertyId);
        GeneratedPlan?.SetNames(NameKeys);
      }
      else
      {
        IndexKeys = new byte[Infos.Length][];
        for (int t = 0; t < Infos.Length; t++)
          IndexKeys[t] = serializer.EncodeKey(t);
        GeneratedPlan?.SetIndexes(IndexKeys);
        Schema = serializer.GetSchemaInfo(type);
      }

      if (serializer.CompileWritersAfter >= 0)
      {
        if (GeneratedPlan is null)
        {
          if (serializer.CompileWritersAfter == 0)
            Compile(serializer);
          else
            _untilCompiled = serializer.CompileWritersAfter;
        }
        else // generated code: counted only where it writes by its loop over the ids (GeneratedWritePlan.CountLoop)
        {
          if (serializer.CompileWritersAfter == 0)
          {
            if (!UnrolledFor(GeneratedPlan, options))
              Compile(serializer);
          }
          else
          {
            GeneratedPlan.LoopPlan = this;
            GeneratedPlan.UntilCompiled = serializer.CompileWritersAfter;
          }
        }
      }
    }

    /// <summary>
    /// The properties of a plan, see <see cref="Infos"/>.
    /// </summary>
    internal static FullPropertyInfo[] PropertiesOf(Serializer serializer, Type type, bool names)
    {
      return names ? FullPropertyInfo.GetSerializedProps(type, serializer.Options) : FullPropertyInfo.GetStaticallyIncludedProps(type, serializer.Options);
    }

    /// <summary>
    /// Whether the generated code writes the layout of the options without its loop over the ids (maps of a collection with SerializeProperties in the array layout aside).
    /// </summary>
    private static bool UnrolledFor(GeneratedWritePlan plan, LsMsgPackOptions options)
    {
      if (options._objectLayout != ObjectLayout.Array)
        return plan.UnrolledMap;
      return options._trimTrailingNulls ? plan.UnrolledTrimmed : plan.Unrolled;
    }

    /// <summary>
    /// Counts an object written by the runtime's plan, and compiles the writer after <see cref="Serializer.CompileWritersAfter"/> of them (in the background).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void CountWrite(Serializer serializer)
    {
      if (_untilCompiled > 0 && --_untilCompiled == 0)
        CompileInBackground(serializer);
    }

    /// <summary>
    /// Compiles on the thread pool, the runtime's plan writes until the compiled writer is set: compiling costs 1-7 ms per type (90% of it the JIT, which optimizes a dynamic method
    /// at once and inlines the writer's methods for every property), which the call that reaches the count should not wait for. The generated code is optimized in the background too (tiered JIT).
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal void CompileInBackground(Serializer serializer)
    {
      ThreadPool.UnsafeQueueUserWorkItem(plan => ((ObjectPlan)plan).Compile(serializer), this); // no ExecutionContext: nothing of the caller's (AsyncLocal values) is needed or kept
    }

    /// <summary>
    /// Compiles the writer of this plan (<see cref="CompiledWriter"/>) and sets it (one store: the plan holds its code); stays with the runtime's plan when it cannot.
    /// Two threads may both compile, the last one is kept.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void Compile(Serializer serializer)
    {
      _untilCompiled = 0;
#if NET5_0_OR_GREATER
      if (!RuntimeFeature.IsDynamicCodeSupported) // never true here (CompiledWriter.Supported), but a constant for NativeAOT: it then leaves out the expression compiler
        return;
#endif
      try
      {
        GeneratedObjectCode code = CompiledWriter.Create(serializer, Type, Infos);
        GeneratedWritePlan plan = code is null ? null : serializer.GeneratedWritePlan(code, Infos, Props);
        if (plan is null)
          return;
        plan.CompiledFor = this;
        ((ICompiledCode)code).Compile(plan, serializer.Options._objectLayout != ObjectLayout.Array);
        Volatile.Write(ref GeneratedPlan, plan);
      }
      catch (Exception) // a type or runtime the expressions do not handle: the runtime's plan writes it, as before (CompiledWriterTests check that the writers are used)
      {
      }
    }

    /// <summary>
    /// Writes the object as a map (LsMsgPack: SerializeObject for an object with properties).
    /// </summary>
    internal void Write(WriteContext c, object value, bool typeId, FullPropertyInfo assignedTo)
    {
      byte[][] keys = c.BeginObject(this, out FullPropertyInfo[] infos); // before the type id, as LsMsgPack resolves the ids first
      GeneratedWritePlan generated = GeneratedPlan;
      if (generated is null)
        CountWrite(c.Serializer);
      if (_array)
      {
        WriteArray(c, value, typeId, assignedTo, infos, generated);
        return;
      }

      int max = Props.Length + 1;
      int at = c.W.ReserveMapHeader(max);
      int count = 0;
      if (typeId)
      {
        c.W.String(string.Empty);
        c.WriteTypeId(this, assignedTo);
        count++;
      }
      else
        SerializationRules.ThrowIfUnresolvableWithSchema(Type, assignedTo, c.UsesSchema);

      c.EnterContainer();
      if (generated != null)
        count += generated.Code.WriteBoxed(c, value, keys, infos, generated, out int end); // WriteUnrolledMap or Write: decided there
      else
      {
        PropWriter[] props = Props;
        for (int t = 0; t < props.Length; t++)
          if (props[t].Write(c, value, keys[t], infos[t]))
            count++;
      }
      c.LeaveContainer();

      c.W.PatchMapHeader(at, max, count);
    }

    /// <summary>
    /// <see cref="ObjectLayout.Array"/> (LsMsgPack: SerializeAsArray): the values in the order of the properties, nil when the filters leave one out, wrapped in a map with the type id when needed.
    /// </summary>
    private void WriteArray(WriteContext c, object value, bool typeId, FullPropertyInfo assignedTo, FullPropertyInfo[] infos, GeneratedWritePlan generated)
    {
      if (typeId)
      {
        c.W.MapHeader(2);
        c.W.String(string.Empty);
        c.WriteTypeId(this, assignedTo);
        c.W.String(MsgPackOptions.ContentKey);
      }
      else
        SerializationRules.ThrowIfUnresolvableAsArray(Type, assignedTo);

      c.EnterContainer();
      PropWriter[] props = Props;
      if (_trim)
        WriteTrimmed(c, value, infos, generated);
      else
      {
        c.W.ArrayHeader(props.Length);
        if (generated != null)
        {
          if (generated.Unrolled)
            generated.Code.WriteUnrolledBoxed(c, value, infos, generated);
          else
            generated.Code.WriteBoxed(c, value, null, infos, generated, out int end);
        }
        else
        {
          for (int t = 0; t < props.Length; t++)
            if (!props[t].Write(c, value, null, infos[t]))
              c.W.Nil();
        }
      }
      c.LeaveContainer();
    }

    /// <summary>
    /// <see cref="MsgPackOptions.TrimTrailingNulls"/>: the nils after the last other value are taken back, the header is written for the values that are left.
    /// </summary>
    private void WriteTrimmed(WriteContext c, object value, FullPropertyInfo[] infos, GeneratedWritePlan generated)
    {
      MsgPackWriter w = c.W;
      PropWriter[] props = Props;
      int at = w.ReserveArrayHeader(props.Length);
      if (generated != null)
      {
        int last = generated.Code.WriteBoxed(c, value, null, infos, generated, out int after);
        w.Pos = after;
        w.PatchArrayHeader(at, props.Length, last);
        return;
      }

      int count = 0;
      int end = w.Pos; // after the last value that is not nil
      for (int t = 0; t < props.Length; t++)
      {
        int start = w.Pos;
        if (!props[t].Write(c, value, null, infos[t]))
          w.Nil();
        if (w.Pos != start + 1 || w.Buf[start] != 0xC0) // nil is the only value of one byte 0xC0
        {
          count = t + 1;
          end = w.Pos;
        }
      }
      w.Pos = end;
      w.PatchArrayHeader(at, props.Length, count);
    }

    /// <summary>
    /// <see cref="Write"/>, <see cref="WriteArray"/> and <see cref="WriteTrimmed"/> for a struct by reference (<see cref="ByRef"/>, see ObjectHandler): no box, no type id (a struct is its own type),
    /// the generated code by reference (<see cref="GeneratedStructCode{T}"/>). A copy so the class path stays as it is: keep the two the same.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal void WriteStruct<T>(WriteContext c, ref T value, FullPropertyInfo assignedTo)
    {
      byte[][] keys = c.BeginObject(this, out FullPropertyInfo[] infos); // before anything else, as LsMsgPack resolves the ids first
      PropWriter[] props = Props;
      GeneratedWritePlan generated = GeneratedPlan;
      if (generated is null)
        CountWrite(c.Serializer);
      if (_array)
      {
        SerializationRules.ThrowIfUnresolvableAsArray(Type, assignedTo);
        c.EnterContainer();
        if (_trim)
          WriteStructTrimmed(c, ref value, infos, generated);
        else
        {
          c.W.ArrayHeader(props.Length);
          if (generated != null)
          {
            if (generated.Unrolled)
              Unsafe.As<GeneratedStructCode<T>>(generated.Code).WriteUnrolled(c, ref value, infos, generated); // the code of the plan's type
            else
            {
              if (generated.UntilCompiled > 0)
                generated.CountLoop();
              Unsafe.As<GeneratedStructCode<T>>(generated.Code).Write(c, ref value, null, infos, generated, out int end);
            }
          }
          else
          {
            for (int t = 0; t < props.Length; t++)
              if (!Unsafe.As<RefPropWriter<T>>(props[t]).Write(c, ref value, null, infos[t])) // ByRef: each is one
                c.W.Nil();
          }
        }
        c.LeaveContainer();
        return;
      }

      int max = props.Length + 1; // as Write reserves it (the header's size)
      int at = c.W.ReserveMapHeader(max);
      int count = 0;
      SerializationRules.ThrowIfUnresolvableWithSchema(Type, assignedTo, c.UsesSchema);
      c.EnterContainer();
      if (generated != null)
      {
        if (generated.UnrolledMap)
          count += Unsafe.As<GeneratedStructCode<T>>(generated.Code).WriteUnrolledMap(c, ref value, keys, infos, generated);
        else
        {
          if (generated.UntilCompiled > 0)
            generated.CountLoop();
          count += Unsafe.As<GeneratedStructCode<T>>(generated.Code).Write(c, ref value, keys, infos, generated, out int end);
        }
      }
      else
      {
        for (int t = 0; t < props.Length; t++)
          if (Unsafe.As<RefPropWriter<T>>(props[t]).Write(c, ref value, keys[t], infos[t]))
            count++;
      }
      c.LeaveContainer();
      c.W.PatchMapHeader(at, max, count);
    }

    /// <summary>
    /// <see cref="WriteTrimmed"/> for a struct by reference, see <see cref="WriteStruct{T}"/>.
    /// </summary>
    private void WriteStructTrimmed<T>(WriteContext c, ref T value, FullPropertyInfo[] infos, GeneratedWritePlan generated)
    {
      MsgPackWriter w = c.W;
      PropWriter[] props = Props;
      int at = w.ReserveArrayHeader(props.Length);
      if (generated != null)
      {
        int after;
        int last;
        if (generated.UnrolledTrimmed)
          last = Unsafe.As<GeneratedStructCode<T>>(generated.Code).WriteUnrolledTrimmed(c, ref value, infos, generated, out after);
        else
        {
          if (generated.UntilCompiled > 0)
            generated.CountLoop();
          last = Unsafe.As<GeneratedStructCode<T>>(generated.Code).Write(c, ref value, null, infos, generated, out after);
        }
        w.Pos = after;
        w.PatchArrayHeader(at, props.Length, last);
        return;
      }

      int count = 0;
      int end = w.Pos; // after the last value that is not nil
      for (int t = 0; t < props.Length; t++)
      {
        int start = w.Pos;
        if (!Unsafe.As<RefPropWriter<T>>(props[t]).Write(c, ref value, null, infos[t]))
          w.Nil();
        if (w.Pos != start + 1 || w.Buf[start] != 0xC0) // nil is the only value of one byte 0xC0
        {
          count = t + 1;
          end = w.Pos;
        }
      }
      w.Pos = end;
      w.PatchArrayHeader(at, props.Length, count);
    }

    /// <summary>
    /// <see cref="Write"/> of a class with an extension data member (<see cref="TypeKind.Extended"/>: ExtendedHandler, Serializer.WriteBoxed; <see cref="Write"/> stays as it is):
    /// its properties by the generated or compiled code where the plan has it (counted and compiled as for <see cref="Write"/>), otherwise by the runtime's writers, then the values it keeps
    /// (LsMsgPackDebug: SerializeComplex, SerializeAsArray). The kept names get their ids before the values (the order of the names in the schema: they all go to this type's entry).
    /// </summary>
    internal void WriteExtended(WriteContext c, object value, bool typeId, FullPropertyInfo assignedTo, ExtensionDataMember extension)
    {
      byte[][] keys = c.BeginObject(this, out FullPropertyInfo[] infos);
      GeneratedWritePlan generated = GeneratedPlan;
      if (generated is null)
        CountWrite(c.Serializer);
      MsgPackWriter w = c.W;
      PropWriter[] props = Props;
      if (_array)
      {
        if (typeId)
        {
          w.MapHeader(2);
          w.String(string.Empty);
          c.WriteTypeId(this, assignedTo);
          w.String(MsgPackOptions.ContentKey);
        }
        else
          SerializationRules.ThrowIfUnresolvableAsArray(Type, assignedTo);
        List<KeptEntry> kept = Kept(c, value, infos, extension, true);
        byte[][] byPosition = null; // the kept values at their positions after the properties
        if (kept != null)
        {
          int length = props.Length;
          for (int t = 0; t < kept.Count; t++)
            length = Math.Max(length, kept[t].Position + 1);
          byPosition = new byte[length - props.Length][];
          for (int t = 0; t < kept.Count; t++)
            byPosition[kept[t].Position - props.Length] = kept[t].Bytes;
        }
        int total = props.Length + (byPosition is null ? 0 : byPosition.Length);

        c.EnterContainer();
        if (_trim)
        {
          int at = w.ReserveArrayHeader(total);
          int count = 0;
          int end;
          if (generated != null)
            count = generated.Code.WriteBoxed(c, value, null, infos, generated, out end); // the number of values up to the last that is not nil, and the position after it
          else
          {
            end = w.Pos;
            for (int t = 0; t < props.Length; t++)
            {
              int start = w.Pos;
              if (!props[t].Write(c, value, null, infos[t]))
                w.Nil();
              if (w.Pos != start + 1 || w.Buf[start] != 0xC0) // nil is the only value of one byte 0xC0
              {
                count = t + 1;
                end = w.Pos;
              }
            }
          }
          if (byPosition != null)
          {
            w.Pos = end;
            for (int t = count; t < props.Length; t++) // the nils taken back, before a kept value
              w.Nil();
            for (int t = props.Length; t < total; t++)
            {
              byte[] bytes = byPosition[t - props.Length];
              if (bytes is null)
                w.Nil();
              else
              {
                w.Raw(bytes); // never nil (ExtensionDataMember.ToWrite leaves it out)
                count = t + 1;
                end = w.Pos;
              }
            }
          }
          w.Pos = end;
          w.PatchArrayHeader(at, total, count);
        }
        else
        {
          w.ArrayHeader(total);
          if (generated != null)
          {
            if (generated.Unrolled)
              generated.Code.WriteUnrolledBoxed(c, value, infos, generated);
            else
              generated.Code.WriteBoxed(c, value, null, infos, generated, out int end);
          }
          else
          {
            for (int t = 0; t < props.Length; t++)
              if (!props[t].Write(c, value, null, infos[t]))
                w.Nil();
          }
          for (int t = props.Length; t < total; t++)
          {
            byte[] bytes = byPosition[t - props.Length];
            if (bytes is null)
              w.Nil();
            else
              w.Raw(bytes);
          }
        }
        c.LeaveContainer();
        return;
      }

      List<KeptEntry> entries = Kept(c, value, infos, extension, false); // before the type id: the names go to this type's entry either way, so the schema is the same as LsMsgPackDebug's
      int max = props.Length + 1 + (entries is null ? 0 : entries.Count);
      int mapAt = w.ReserveMapHeader(max);
      int written = 0;
      if (typeId)
      {
        w.String(string.Empty);
        c.WriteTypeId(this, assignedTo);
        written++;
      }
      else
        SerializationRules.ThrowIfUnresolvableWithSchema(Type, assignedTo, c.UsesSchema);
      c.EnterContainer();
      if (generated != null)
        written += generated.Code.WriteBoxed(c, value, keys, infos, generated, out int end); // WriteUnrolledMap or Write: decided there
      else
      {
        for (int t = 0; t < props.Length; t++)
          if (props[t].Write(c, value, keys[t], infos[t]))
            written++;
      }
      if (entries != null)
      {
        for (int t = 0; t < entries.Count; t++)
        {
          c.Serializer.WriteId(c, entries[t].Key);
          w.Raw(entries[t].Bytes);
          written++;
        }
      }
      c.LeaveContainer();
      w.PatchMapHeader(mapAt, max, written);
    }

    /// <summary>
    /// The values the object keeps (see ExtensionDataMember.ToWrite), with the indexed schema at the positions of their names in the type's entry. Null for none.
    /// </summary>
    private List<KeptEntry> Kept(WriteContext c, object value, FullPropertyInfo[] infos, ExtensionDataMember extension, bool array)
    {
      List<KeptEntry> kept = extension.ToWrite(value, infos, array, c.UsesSchema, c.Serializer.Options);
      return kept != null && c.UsesSchema ? c.KeptIds(this, kept) : kept;
    }

    /// <summary>
    /// Writes the properties into a map that is being written (a collection with <c>SerializeProperties</c>).
    /// </summary>
    /// <returns>The number of entries written</returns>
    internal int WriteProperties(WriteContext c, object value, byte[][] keys, FullPropertyInfo[] infos)
    {
      GeneratedWritePlan generated = GeneratedPlan;
      if (generated != null)
        return generated.Code.WriteBoxed(c, value, keys, infos, generated, out int end);
      CountWrite(c.Serializer);

      int count = 0;
      PropWriter[] props = Props;
      for (int t = 0; t < props.Length; t++)
        if (props[t].Write(c, value, keys[t], infos[t]))
          count++;
      return count;
    }
  }

  /// <summary>
  /// An object with an anonymous type written as a map of its property names and values, without a type id and not in the schema, whatever the layout (LsMsgPack: SerializeByNames, see SerializationRules.WritesByNames).
  /// <para>Custom property id resolvers are asked once per type (FullPropertyInfo.GetNamedProps), as in names mode.</para>
  /// </summary>
  internal sealed class NamesPlan
  {
    private readonly FullPropertyInfo[] _infos;
    private readonly PropWriter[] _props;
    private readonly byte[][] _keys;

    internal NamesPlan(Serializer serializer, Type type)
    {
      _infos = FullPropertyInfo.GetNamedProps(type, serializer.Options);
      _props = new PropWriter[_infos.Length];
      _keys = new byte[_infos.Length][];
      for (int t = 0; t < _infos.Length; t++)
      {
        _props[t] = PropWriter.Create(serializer, _infos[t]);
        _keys[t] = serializer.EncodeKey(_infos[t].PropertyId);
      }
    }

    internal void Write(WriteContext c, object value)
    {
      bool byNames = c.ByNames;
      c.ByNames = true; // the values below it are written by names as far as they have anonymous types
      PropWriter[] props = _props;
      int at = c.W.ReserveMapHeader(props.Length);
      int count = 0;
      c.EnterContainer();
      for (int t = 0; t < props.Length; t++)
        if (props[t].Write(c, value, _keys[t], _infos[t]))
          count++;
      c.LeaveContainer();
      c.W.PatchMapHeader(at, props.Length, count);
      c.ByNames = byNames;
    }
  }

  /// <summary>
  /// Which dynamic filters apply (LsMsgPack: MsgPackSettings.DynamicFilters).
  /// </summary>
  internal enum FilterMode
  {
    None,

    /// <summary>
    /// Only <see cref="FilterDefaultValues"/>: evaluated per type without boxing.
    /// </summary>
    DefaultValues,
    Custom
  }

  /// <summary>
  /// Writes one property: applies the dynamic filters, then writes the key and the value (LsMsgPack: AddProperties).
  /// </summary>
  internal abstract class PropWriter
  {
    protected readonly Serializer Serializer;

    /// <summary>
    /// The filters are asked with the value boxed: other filters than FilterDefaultValues, or a [DefaultValue] on the property.
    /// </summary>
    internal readonly bool BoxedFilters;
    protected readonly bool NoFilters;

    protected PropWriter(Serializer serializer, FullPropertyInfo info)
    {
      Serializer = serializer;
      NoFilters = serializer.Filters == FilterMode.None && !serializer.CallsShouldSerialize(info);
      BoxedFilters = IsBoxed(serializer, info);
    }

    /// <param name="key">The encoded property id, null for the array layout (only the value)</param>
    /// <returns>false when the filters left the value out (nothing was written)</returns>
    internal abstract bool Write(WriteContext c, object target, byte[] key, FullPropertyInfo info);

    /// <summary>
    /// A <see cref="RefPropWriter{T}"/>: writes the property of a struct by reference.
    /// </summary>
    internal virtual bool ByRef
    {
      get { return false; }
    }

    /// <summary>
    /// The filter mode of a property as the type argument of <see cref="PropWriter{TTarget, TValue, TFilter}"/> and <see cref="StructPropWriter{TTarget, TValue, TFilter}"/>:
    /// <see cref="NoFilter"/>, <see cref="DefaultValuesFilter"/>, <see cref="BoxedFilter"/> or, for a property with a ShouldSerialize method, one of the typed modes calling it
    /// (<see cref="Serializer.TypedShouldSerializeFilter"/>; only <see cref="PropWriter{TTarget, TValue, TFilter}"/> has them, a struct's method is called boxed). Decided once per property, not tested per value.
    /// </summary>
    /// <param name="declaring">The class or struct the writer reads the property of (its TTarget)</param>
    internal static Type FilterType(Serializer serializer, FullPropertyInfo info, Type declaring)
    {
      if (serializer.CallsShouldSerialize(info))
        return serializer.TypedShouldSerializeFilter(info, declaring) ?? typeof(BoxedFilter);
      if (serializer.Filters == FilterMode.None)
        return typeof(NoFilter);
      return IsBoxed(serializer, info) ? typeof(BoxedFilter) : typeof(DefaultValuesFilter);
    }

    private static bool IsBoxed(Serializer serializer, FullPropertyInfo info)
    {
      return serializer.Filters == FilterMode.Custom || info.CustomAttributes.ContainsKey(nameof(DefaultValueAttribute)) || serializer.CallsShouldSerialize(info);
    }

    /// <summary>
    /// Asks the dynamic filters. The writers ask them (and the ShouldSerialize methods, also typed and in the compiled writers) for every value of a map entry, but not for a null array item
    /// (<c>key</c> null): a value the filters leave out is nil in the array layout too, so their answer cannot change the bytes, and LsMsgPackDebug's array layout does not ask them either.
    /// Each writer tests <c>key != null || value != null</c> itself (for a value type the JIT drops it).
    /// </summary>
    /// <param name="owner">The object owning the property, for the filters that take it (<see cref="IMsgPackPropertyIncludeWithOwner"/>; a struct boxed, see <see cref="Serializer.OwnerFilters"/>)</param>
    internal bool IncludeBoxed(object value, FullPropertyInfo info, object owner)
    {
      return MsgPackOptions.IncludeDynamically(Serializer.Options._dynamicFilters, info, owner, value);
    }

    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "Only when the runtime supports dynamic code (CanBindDelegates), a failure falls back to reflection.")]
    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = TrimReasons.Fallback)] // StructPropWriter's struct constraint (for BoxedValue.Ref) asks for a parameterless constructor, none is called
    [UnconditionalSuppressMessage("Trimming", "IL2076", Justification = TrimReasons.Fallback)] // the same, as the .NET 10 tools report it
    internal static PropWriter Create(Serializer serializer, FullPropertyInfo info)
    {
      PropertyInfo property = info.PropertyInfo;
      if (property is null)
        return CreateForField(serializer, info, info.FieldInfo);
      PropWriter generated = serializer.GeneratedProperty(property)?.CreateWriter(serializer, info); // the getter of the source generator
      if (generated != null)
        return generated;

      MethodInfo get = property.GetGetMethod(true);
      if (get != null && !get.IsStatic && !property.DeclaringType.ContainsGenericParameters && serializer.CanBindDelegates)
      {
        try
        {
          Type writerType = (property.DeclaringType.IsValueType ? typeof(StructPropWriter<,,>) : typeof(PropWriter<,,>)).MakeGenericType(property.DeclaringType, property.PropertyType, FilterType(serializer, info, property.DeclaringType));
          return (PropWriter)Activator.CreateInstance(writerType, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public, null, new object[] { serializer, info, get }, null);
        }
        catch (Exception) // e.g. a runtime that cannot create the generic type, use reflection
        {
        }
      }
      else if (get != null && !get.IsStatic && SharesCode(property.DeclaringType, property.PropertyType))
      {
        PropWriter shared = Shared(serializer, typeof(PropWriter<,,>), new[] { property.DeclaringType, property.PropertyType, FilterType(serializer, info, property.DeclaringType) }, serializer, info, get) as PropWriter;
        if (shared != null)
          return shared;
      }
      else if (get != null && !get.IsStatic && SharesValueCode(property.DeclaringType, property.PropertyType, out Type written))
      {
        Type filter = FilterType(serializer, info, property.DeclaringType);
        if (filter != typeof(BoxedFilter)) // asked boxed either way, and an enum as itself: the boxed writer
        {
          object handler = written == property.PropertyType ? null : serializer.EnumNumberHandler(info, written); // null too when the enum is not written as its number
          PropWriter shared = null;
          if (handler != null)
            shared = Shared(serializer, typeof(PropWriter<,,>), new[] { property.DeclaringType, written, filter }, serializer, info, get, handler) as PropWriter;
          else if (written == property.PropertyType)
            shared = Shared(serializer, typeof(PropWriter<,,>), new[] { property.DeclaringType, written, filter }, serializer, info, get) as PropWriter;
          if (shared != null)
            return shared;
        }
      }
      return new BoxedPropWriter(serializer, info);
    }

    /// <summary>
    /// Without dynamic code (NativeAOT): a property of a class whose type is a class too (strings, nested objects, collections) gets the typed writer or reader all the same,
    /// since instantiations over reference types run one shared code that <see cref="Serializer.ReflectionInstantiations"/> keeps (bound to the property's method by
    /// <c>Delegate.CreateDelegate</c>, no dynamic code). Value types: see <see cref="SharesValueCode"/>.
    /// <para>Only the net8.0 build (NativeAOT) and with <see cref="MsgPackOptions.CompilePropertyAccessors"/>: the .NET Standard builds run on Unity's IL2CPP and Mono's AOT,
    /// where a generic type made at runtime may fail only when its code runs (not where it is made, which falls back), so they keep reflection.</para>
    /// </summary>
    internal static bool SharesCode(Type declaring, Type type)
    {
#if NET8_0_OR_GREATER
      return MsgPackOptions.CompilePropertyAccessors && !declaring.IsValueType && !declaring.ContainsGenericParameters && !type.IsValueType && !type.IsByRef && !type.IsPointer && !type.ContainsGenericParameters;
#else
      return false;
#endif
    }

    /// <summary>
    /// As <see cref="SharesCode"/> for a property of a value type: code over a value type is only shared by the classes declaring the property, so the library keeps it for the usual
    /// value types and their nullables (<see cref="Serializer.KeepsCodeFor"/>). An enum has the code of its underlying integer type, which its get and set methods can be bound to
    /// (the runtimes allow it for the enum itself, not for its nullable). Other value types (structs of the application, nullable enums) stay boxed, by reflection.
    /// </summary>
    /// <param name="value">The type argument for the value: <paramref name="type"/>, or the underlying type of an enum</param>
    internal static bool SharesValueCode(Type declaring, Type type, out Type value)
    {
      value = type;
#if NET8_0_OR_GREATER
      if (!MsgPackOptions.CompilePropertyAccessors || declaring.IsValueType || declaring.ContainsGenericParameters || !type.IsValueType)
        return false;
      if (type.IsEnum)
        value = Enum.GetUnderlyingType(type);
      return Serializer.KeepsCodeFor(value);
#else
      return false;
#endif
    }

    /// <returns>null when the runtime has no code for it (then by reflection)</returns>
    internal static object Shared(Serializer serializer, Type definition, Type[] arguments, params object[] constructorArguments)
    {
      try
      {
        return serializer.CreateInstantiation(definition, arguments, constructorArguments);
      }
      catch (Exception) // e.g. a method that cannot be bound (trimmed): reflection, as before
      {
        return null;
      }
    }

    /// <summary>
    /// A field: read by the getter of the source generator, or a typed delegate compiled from an expression when the plan is built (not after some uses: PGO then profiles the final code), as a property's getter is bound.
    /// </summary>
    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "Only when the runtime supports dynamic code (CanBindDelegates), a failure falls back to reflection.")]
    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = TrimReasons.Fallback)] // as Create
    [UnconditionalSuppressMessage("Trimming", "IL2076", Justification = TrimReasons.Fallback)]
    private static PropWriter CreateForField(Serializer serializer, FullPropertyInfo info, FieldInfo field)
    {
      PropWriter generated = serializer.GeneratedProperty(field)?.CreateWriter(serializer, info);
      if (generated != null)
        return generated;
      Type declaring = field.DeclaringType;
      if (!field.IsStatic && !declaring.ContainsGenericParameters && serializer.CanBindDelegates)
      {
        try
        {
          Type writerType = (declaring.IsValueType ? typeof(StructPropWriter<,,>) : typeof(PropWriter<,,>)).MakeGenericType(declaring, field.FieldType, FilterType(serializer, info, declaring));
          return (PropWriter)Activator.CreateInstance(writerType, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public, null, new object[] { serializer, info, field }, null);
        }
        catch (Exception) // e.g. a runtime that cannot create the generic type or compile the expression, use reflection
        {
        }
      }
      return new BoxedPropWriter(serializer, info);
    }
  }

  /// <summary>
  /// The filter modes of the typed property writers (a type argument: the JIT drops the tests of the other modes, see <see cref="PropWriter.FilterType"/>).
  /// </summary>
  internal struct NoFilter
  {
  }

  /// <summary>
  /// Only FilterDefaultValues, typed (<see cref="ValueHandler{T}.IncludeByDefault"/>).
  /// </summary>
  internal struct DefaultValuesFilter
  {
  }

  /// <summary>
  /// The dynamic filters with the value boxed (<see cref="PropWriter.BoxedFilters"/>).
  /// </summary>
  internal struct BoxedFilter
  {
  }

  /// <summary>
  /// Only FilterShouldSerialize: its method called through the typed delegate (ShouldSerializeMethod.Typed), the value not boxed (<see cref="Serializer.TypedShouldSerializeFilter"/>).
  /// </summary>
  internal struct ShouldSerializeFilter
  {
  }

  /// <summary>
  /// FilterDefaultValues, FilterShouldSerialize (in that order: the method is asked first), both typed.
  /// </summary>
  internal struct ShouldSerializeThenDefaultsFilter
  {
  }

  /// <summary>
  /// FilterShouldSerialize, FilterDefaultValues (the default check first: the method is not called for a default value), both typed.
  /// </summary>
  internal struct DefaultsThenShouldSerializeFilter
  {
  }

  /// <summary>
  /// A property (or field) read through a typed delegate, the value is not boxed. <typeparamref name="TFilter"/>: the filter mode (<see cref="PropWriter.FilterType"/>).
  /// </summary>
  internal sealed class PropWriter<TTarget, TValue, TFilter> : PropWriter where TTarget : class where TFilter : struct
  {
    private readonly Func<TTarget, TValue> _get;
    private readonly FullPropertyInfo _declared;
    private ValueHandler<TValue> _handler;

    /// <summary>
    /// The ShouldSerialize method of the property, with the modes that call it typed (see <see cref="PropWriter.FilterType"/>).
    /// </summary>
    private readonly Func<TTarget, bool> _shouldSerialize;

    /// <summary>
    /// A decimal written by the built-in extension: its type code, -1 otherwise (see <see cref="DecimalCodeOf"/>).
    /// </summary>
    private readonly int _decimalCode;

    public PropWriter(Serializer serializer, FullPropertyInfo info, MethodInfo get) : base(serializer, info)
    {
      _declared = info;
      _get = (Func<TTarget, TValue>)Delegate.CreateDelegate(typeof(Func<TTarget, TValue>), get);
      _shouldSerialize = ShouldSerializeOf(info);
      _decimalCode = DecimalCodeOf(serializer, info);
    }

    /// <param name="get">Of an enum property, <typeparamref name="TValue"/> is its underlying type (<see cref="PropWriter.SharesValueCode"/>)</param>
    /// <param name="handler">Writes the enum's number, whatever is configured for the integer type itself</param>
    public PropWriter(Serializer serializer, FullPropertyInfo info, MethodInfo get, ValueHandler<TValue> handler) : base(serializer, info)
    {
      _declared = info;
      _get = (Func<TTarget, TValue>)Delegate.CreateDelegate(typeof(Func<TTarget, TValue>), get);
      _handler = handler;
      _decimalCode = -1;
    }

    /// <param name="field">Read by a delegate compiled from an expression</param>
    public PropWriter(Serializer serializer, FullPropertyInfo info, FieldInfo field) : this(serializer, info, FieldDelegates.Getter<TTarget, TValue>(field))
    {
    }

    /// <param name="get">The getter of the source generator</param>
    internal PropWriter(Serializer serializer, FullPropertyInfo info, Func<TTarget, TValue> get) : base(serializer, info)
    {
      _declared = info;
      _get = get;
      _shouldSerialize = ShouldSerializeOf(info);
      _decimalCode = DecimalCodeOf(serializer, info);
    }

    /// <summary>
    /// A decimal property without filters or with FilterDefaultValues only, whose handler is the built-in extension: Write writes its 16 bytes itself, as two halves of the value the getter returned
    /// (x64 Unix returns the decimal in two registers; passing it on as a struct copied it with one 16 byte load of those two stores, stalling store forwarding: ~3% of writing invoices before the writers are compiled).
    /// </summary>
    private static int DecimalCodeOf(Serializer serializer, FullPropertyInfo info)
    {
      if (typeof(TValue) != typeof(decimal) || (typeof(TFilter) != typeof(NoFilter) && typeof(TFilter) != typeof(DefaultValuesFilter)))
        return -1;
      return serializer.Handler<TValue>(info) is DecimalHandler handler ? handler.BuiltInCode : -1;
    }

    private static Func<TTarget, bool> ShouldSerializeOf(FullPropertyInfo info)
    {
      if (typeof(TFilter) == typeof(ShouldSerializeFilter) || typeof(TFilter) == typeof(ShouldSerializeThenDefaultsFilter) || typeof(TFilter) == typeof(DefaultsThenShouldSerializeFilter))
        return (Func<TTarget, bool>)info.Attributes.ShouldSerialize.Typed;
      return null;
    }

    internal override bool Write(WriteContext c, object target, byte[] key, FullPropertyInfo info)
    {
      TValue value;
      try
      {
        value = _get(Unsafe.As<TTarget>(target)); // the plan of the target's type (or a type deriving from TTarget): no cast, which in shared generic code is a lookup per property
      }
      catch (TargetInvocationException ex) when (ex.InnerException != null)
      {
        System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
        throw;
      }

      if (typeof(TValue) == typeof(decimal) && _decimalCode >= 0)
      {
        ulong first = Unsafe.As<TValue, ulong>(ref value); // the flags and the high 32 bits
        ulong second = Unsafe.Add(ref Unsafe.As<TValue, ulong>(ref value), 1); // the low 64 bits
        if (typeof(TFilter) == typeof(DefaultValuesFilter) && (Unsafe.Add(ref Unsafe.As<TValue, uint>(ref value), 1) | second) == 0) // DecimalHandler.IsZero: the high 32 bits follow the flags
          return false;
        MsgPackWriter w = c.W;
        if (key != null)
          w.Raw(key);
        w.Ensure(18);
        byte[] b = w.Buf;
        int at = w.Pos;
        b[at] = 0xD8; // fixext16, as DecimalHandler.Write
        b[at + 1] = unchecked((byte)_decimalCode);
        Unsafe.WriteUnaligned(ref b[at + 2], first);
        Unsafe.WriteUnaligned(ref b[at + 10], second);
        w.Pos = at + 18;
        return true;
      }

      ValueHandler<TValue> handler = _handler ?? (_handler = Serializer.Handler<TValue>(_declared));
      if (typeof(TFilter) == typeof(BoxedFilter))
      {
        if ((key != null || value != null) && !IncludeBoxed(value, info, target)) // a null array item is nil whatever the filters say: not asked (see IncludeBoxed)
          return false;
      }
      else if (typeof(TFilter) == typeof(DefaultValuesFilter))
      {
        if (!handler.IncludeByDefault(value, info))
          return false;
      }
      else if (typeof(TFilter) == typeof(ShouldSerializeFilter))
      {
        if ((key != null || value != null) && !_shouldSerialize(Unsafe.As<TTarget>(target)))
          return false;
      }
      else if (typeof(TFilter) == typeof(ShouldSerializeThenDefaultsFilter))
      {
        if ((key != null || value != null) && (!_shouldSerialize(Unsafe.As<TTarget>(target)) || !handler.IncludeByDefault(value, info)))
          return false;
      }
      else if (typeof(TFilter) == typeof(DefaultsThenShouldSerializeFilter))
      {
        if (!handler.IncludeByDefault(value, info) || !_shouldSerialize(Unsafe.As<TTarget>(target)))
          return false;
      }

      if (key != null)
        c.W.Raw(key);
      if (value == null)
        c.W.Nil();
      else
        handler.Write(c, value, info);
      return true;
    }
  }

  /// <summary>
  /// Writes a property of a struct of type <typeparamref name="T"/> by reference (see <see cref="ObjectPlan.WriteStruct{T}"/>). Without a struct constraint, so ObjectHandler can call it.
  /// </summary>
  internal abstract class RefPropWriter<T> : PropWriter
  {
    protected RefPropWriter(Serializer serializer, FullPropertyInfo info) : base(serializer, info)
    {
    }

    internal sealed override bool ByRef
    {
      get { return true; }
    }

    /// <inheritdoc cref="PropWriter.Write"/>
    internal abstract bool Write(WriteContext c, ref T target, byte[] key, FullPropertyInfo info);
  }

  /// <summary>
  /// A property of a struct read through a typed delegate on the struct by reference (in the caller's value, see ObjectPlan.WriteStruct, or in a box: a struct written as an object), the value is not boxed.
  /// The same as <see cref="PropWriter{TTarget, TValue, TFilter}.Write"/> after the getter: keep the two the same (the class writer is not changed for this, it is the usual path).
  /// </summary>
  internal sealed class StructPropWriter<TTarget, TValue, TFilter> : RefPropWriter<TTarget> where TTarget : struct where TFilter : struct
  {
    private readonly StructGetter<TTarget, TValue> _get;
    private readonly FullPropertyInfo _declared;
    private ValueHandler<TValue> _handler;

    /// <param name="get">Bound as an open instance delegate: its first parameter is the struct by reference</param>
    public StructPropWriter(Serializer serializer, FullPropertyInfo info, MethodInfo get) : base(serializer, info)
    {
      _declared = info;
      _get = (StructGetter<TTarget, TValue>)Delegate.CreateDelegate(typeof(StructGetter<TTarget, TValue>), get);
    }

    /// <param name="field">Read by reference by a delegate compiled from an expression</param>
    public StructPropWriter(Serializer serializer, FullPropertyInfo info, FieldInfo field) : this(serializer, info, FieldDelegates.StructGetter<TTarget, TValue>(field))
    {
    }

    /// <param name="get">The getter of the source generator</param>
    internal StructPropWriter(Serializer serializer, FullPropertyInfo info, StructGetter<TTarget, TValue> get) : base(serializer, info)
    {
      _declared = info;
      _get = get;
    }

    internal override bool Write(WriteContext c, object target, byte[] key, FullPropertyInfo info)
    {
      return Write(c, ref BoxedValue.Ref<TTarget>(target), key, info); // in the box, without copying the struct
    }

    internal override bool Write(WriteContext c, ref TTarget target, byte[] key, FullPropertyInfo info)
    {
      TValue value = _get(ref target);

      ValueHandler<TValue> handler = _handler ?? (_handler = Serializer.Handler<TValue>(_declared));
      if (typeof(TFilter) == typeof(BoxedFilter))
      {
        if ((key != null || value != null) && !IncludeBoxed(value, info, Serializer.OwnerFilters ? (object)target : null)) // a copy in a box, only for the filters that take the owner; a null array item is not asked (see IncludeBoxed)
          return false;
      }
      else if (typeof(TFilter) == typeof(DefaultValuesFilter))
      {
        if (!handler.IncludeByDefault(value, info))
          return false;
      }

      if (key != null)
        c.W.Raw(key);
      if (value == null)
        c.W.Nil();
      else
        handler.Write(c, value, info);
      return true;
    }
  }

  /// <summary>
  /// A property read by reflection (static properties, or when delegates cannot be bound), the value is written like any boxed value.
  /// </summary>
  internal sealed class BoxedPropWriter : PropWriter
  {
    private readonly FullPropertyInfo _declared;

    /// <summary>
    /// The property's type when it is a value type (not nullable) without a member converter or enum format of its own: every value has that type, so its
    /// <see cref="WriteTypeInfo"/> is kept here (<see cref="_typeInfo"/>) instead of a lookup by the value's type (NativeAOT writes such properties boxed). Null otherwise.
    /// </summary>
    private readonly Type _valueType;
    private WriteTypeInfo _typeInfo;

    public BoxedPropWriter(Serializer serializer, FullPropertyInfo info) : base(serializer, info)
    {
      _declared = info;
      Type type = info.DeclaredType;
      if (type != null && type.IsValueType && Nullable.GetUnderlyingType(type) is null && info.MemberConverter is null && info.Attributes?.EnumFormat is null)
        _valueType = type;
    }

    internal override bool Write(WriteContext c, object target, byte[] key, FullPropertyInfo info)
    {
      object value = _declared.GetValue(target);
      if (!NoFilters && (key != null || value != null) && !IncludeBoxed(value, info, target)) // a null array item is not asked (see IncludeBoxed)
        return false;

      if (key != null)
        c.W.Raw(key);
      if (_valueType != null && value != null) // WriteMemberValue's WriteBoxed without the lookup
        Serializer.WriteBoxedAs(c, value, _valueType, _typeInfo ?? (_typeInfo = Serializer.GetTypeInfo(_valueType)), info);
      else
        Serializer.WriteMemberValue(c, value, info);
      return true;
    }
  }
}
