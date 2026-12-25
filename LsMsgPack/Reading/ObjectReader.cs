using LsMsgPack;
using LsMsgPack.Generated;
using LsMsgPack.Meta;
using LsMsgPack.TypeResolving.Types;
using System;
using System.ComponentModel;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
#if NETSTANDARD2_1_OR_GREATER || NET5_0_OR_GREATER
using System.Reflection.Emit;
#endif
using System.Text;
using System.Threading;

namespace LsMsgPack.Reading
{
  /// <summary>
  /// Reads a map into an object with properties: the type id (when it is the first key) picks the type, the keys are looked up by name or by schema index.
  /// Anything unexpected (a wrapped value, a type id elsewhere, keys of another kind, custom resolvers) is read as LsMsgPack does.
  /// </summary>
  /// <remarks>A struct is read into a local by reference when the plan allows it (<see cref="ReadPlan.ByRef"/>), otherwise into a box the plan creates (its properties are set in the box,
  /// see StructPropReader), unboxed at the end.</remarks>
  internal sealed class ObjectReader<T> : ValueReader<T>
  {
    private readonly Serializer _serializer;
    private ReadPlan _plan;

    /// <summary>
    /// The plans of the assignable types the type ids named last: a polymorphic list or property usually holds a few, comparing them costs less than per value the hash of a <see cref="Type"/> (a call into the runtime), a dictionary lookup and IsAssignableFrom.
    /// </summary>
    private ReadPlan[] _derived = new ReadPlan[0];
    private const int MostDerived = 8;

    internal ObjectReader(Serializer serializer)
    {
      _serializer = serializer;
    }

    internal override T Read(ReadContext c, FullPropertyInfo assignedTo)
    {
      int start = c.R.Pos;
      if (c.R.TryReadNil())
        return default(T); // null, a struct's default as Core converts a nil

      if (c.Unusual) // objects read as LsMsgPack does, or the differences are collected (values declared as object: Core reports them)
        return _serializer.SlowObjects || typeof(T) == typeof(object) ? Slow(c, start, assignedTo) : ReadReporting(c, start, assignedTo);

      int count = c.R.TryReadMapHeader();
      if (count < 0)
      {
        int items = c.R.TryReadArrayHeader(); // ObjectLayout.Array
        if (items < 0 || Plan is null)
          return Slow(c, start, assignedTo);
        return ReadPositional(c, Plan, items, start, assignedTo);
      }

      ReadPlan plan = null;
      if (count > 0 && c.R.Peek() == 0xA0) // the type id (key "") is written first
      {
        c.R.Pos++;
        Type type = ReadTypeId(c, assignedTo);
        if (type is null)
          return Slow(c, start, assignedTo);
        plan = type == typeof(T) ? Plan : Derived(type);
        if (plan is null) // LsMsgPack's way refuses a type that is not assignable
          return Slow(c, start, assignedTo);
        if (type != typeof(T) && _serializer.Options._typeGuard != null) // the type guard, before the instance is created (see docs/security.md)
          TypeResolver.ThrowIfNotAllowed(type, typeof(T), assignedTo, _serializer.Options, type);
        count--;

        if (count == 1 && c.R.Pos + 1 < c.R.End &&c.R.Buf[c.R.Pos] == 0xA1 && c.R.Buf[c.R.Pos + 1] == (byte)'@') // ObjectLayout.Array with a type id: { "": typeId, "@": [values] }
        {
          c.R.Pos += 2;
          int items = c.R.TryReadArrayHeader();
          if (items < 0)
            return Slow(c, start, assignedTo);
          return ReadPositional(c, plan, items, start, assignedTo);
        }
      }
      else
      {
        plan = Plan;
        if (plan is null) // abstract or not an object with properties
          return Slow(c, start, assignedTo);
      }

      PropReader[] bound = null;
      if (c.Schema && count > 0) // no keys, nothing to bind: a type without serialized members has no schema entry (Core's ValueConverter.ConvertMap creates it without looking)
      {
        bound = c.Bound.Binding(plan);
        if (bound is null)
          return Slow(c, start, assignedTo);
      }

      if (typeof(T).IsValueType && plan.ByRef) // the JIT drops the test for classes (a struct's plan is the plan of T: no other type is assignable to it)
        return ReadByRef(c, plan, bound, count, start, assignedTo);

      if (plan.Map) // the reader of the source generator: the same loop, apart so this method stays as small as without it (inlined here the runtime's maps read 2-5% slower)
        return ReadGeneratedMap(c, plan, bound, count, start, assignedTo);
      if (plan.MapUnlessCamelCase && plan.KeysAreNames(c)) // PropertyNameCaseInsensitive: the same, unless the keys are in camelCase (a test only with the option)
        return ReadGeneratedMap(c, plan, bound, count, start, assignedTo);

      int depth = c.Depth;
      c.Enter();
      object result = plan.Create(c, start);
      int next = 0; // names are usually written in the order of the properties
      for (int t = 0; t < count; t++)
      {
        PropReader prop;
        if (c.Schema)
        {
          if (!c.R.TryReadInt64(out long index))
            return Restart(c, start, depth, assignedTo);
          prop = index >= 0 && index < bound.Length ? bound[index] : null;
        }
        else
        {
          int length = c.R.TryReadStringHeader();
          if (length <= 0 || (length == 1 && c.R.Buf[c.R.Pos] == (byte)'@')) // another kind of key, or a reserved one ("" or "@")
            return Restart(c, start, depth, assignedTo);
          prop = plan.FindByName(c.R.Buf, c.R.Pos, length, ref next);
          c.R.Pos += length;
        }

        if (prop is null)
        {
          if (plan.Extended) // a class with extension data keeps it: LsMsgPack.Core reads the object again (only an object that has such a member)
            return Restart(c, start, depth, assignedTo);
          c.R.Skip(c.Depth); // not a property of this type (removed, or ignored here)
        }
        else if (prop.GeneratedId < 0 || !plan.Code.ReadValueBoxed(c, result, prop.GeneratedId, plan.GeneratedRead)) // the code of an older source generator (version 1, 2): a call per value; the runtime's when it does not read the value
          prop.Read(c, result);
      }
      c.Depth = depth;
      if (plan.Finishes) // the values were collected for the constructor, or callbacks
        result = plan.Finish(result);
      return Typed(result);
    }

    /// <summary>
    /// The loop of <see cref="Read"/> by the source generator's code (<see cref="ReadPlan.Map"/>; a constructor with values: only the compiled reader, CompiledReader.CreateWithValues).
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private T ReadGeneratedMap(ReadContext c, ReadPlan plan, PropReader[] bound, int count, int start, FullPropertyInfo assignedTo)
    {
      int depth = c.Depth;
      c.Enter();
      object result = plan.Create(c, start);
      if (!plan.Code.ReadMapBoxed(c, result, plan, bound, count, plan.GeneratedRead))
        return Restart(c, start, depth, assignedTo);
      c.Depth = depth;
      if (plan.Finishes) // created by the constructor with values (the compiled reader did, or the runtime's loop it handed over to), or callbacks
        result = plan.Finish(result);
      return Typed(result);
    }

    /// <summary>
    /// An object written as an array (<see cref="ObjectLayout.Array"/>), the header is read: the values by position, or with the schema by the names of the schema.
    /// A nil sets the value the writer leaves out (PropReader.ReadNil), values after the end of the array are left as the constructor made them (LsMsgPack: ValueConverter.ConvertPositional).
    /// </summary>
    private T ReadPositional(ReadContext c, ReadPlan plan, int items, int start, FullPropertyInfo assignedTo)
    {
      PropReader[] props = plan.Props;
      if (c.Schema && items > 0)
      {
        props = c.Bound.Binding(plan);
        if (props is null) // not in the schema (LsMsgPack takes the properties in its own order)
          return Slow(c, start, assignedTo);
      }

      if (typeof(T).IsValueType && plan.ByRef)
        return ReadPositionalByRef(c, plan, props, items);

      int depth = c.Depth;
      c.Enter();
      object result = plan.Create(c, start);
      if (plan.Positional) // the reader of the source generator: the same loop
        plan.Code.ReadPositionalBoxed(c, result, props, items, plan.GeneratedRead);
      else
      {
        for (int t = 0; t < items; t++)
        {
          if (t >= props.Length || props[t] is null)
          {
            if (plan.Extended && c.R.Peek() != 0xC0) // a class with extension data keeps it (not a nil: a value left out), see Read
              return Restart(c, start, depth, assignedTo);
            c.R.Skip(c.Depth); // not a property of this type (added by a newer writer, or ignored here)
          }
          else if (c.R.TryReadNil())
            props[t].ReadNil(result);
          else
            props[t].Read(c, result);
        }
      }
      c.Depth = depth;
      if (plan.Finishes) // the values were collected for the constructor, or callbacks
        result = plan.Finish(result);
      return Typed(result);
    }

    /// <summary>
    /// An object of a plan is of its type, which is <typeparamref name="T"/> or assignable to it (<see cref="Derived"/>): no cast per object, it walks the base classes of a derived type.
    /// </summary>
    private static T Typed(object result)
    {
      return typeof(T).IsValueType ? (T)result : Unsafe.As<object, T>(ref result);
    }

    /// <returns>The plan of a type a type id named, null when it has none or is not assignable to <typeparamref name="T"/></returns>
    private ReadPlan Derived(Type type)
    {
      ReadPlan[] known = _derived;
      for (int t = known.Length - 1; t >= 0; t--)
      {
        if (known[t].Type == type)
          return known[t];
      }

      ReadPlan plan = _serializer.GetReadPlan(type);
      if (plan is null || !typeof(T).IsAssignableFrom(type))
        return null;
      if (known.Length < MostDerived) // a copy, other threads read the array (one that adds at the same time may get lost, it comes back)
      {
        ReadPlan[] more = new ReadPlan[known.Length + 1];
        Array.Copy(known, more, known.Length);
        more[known.Length] = plan;
        _derived = more;
      }
      return plan;
    }

    private T Restart(ReadContext c, int start, int depth, FullPropertyInfo assignedTo)
    {
      c.Depth = depth;
      c.References?.Unregister(start); // ReferenceHandling.Preserve: the object read so far is dropped (the values in it were read whole: they stay)
      return Slow(c, start, assignedTo);
    }

    #region Structs by reference

    /// <summary>
    /// The loop of <see cref="Read"/> for a struct (<see cref="ReadPlan.ByRef"/>): its properties are set in a local by reference, without a box (the generated code by reference, <see cref="GeneratedStructCode{T}"/>;
    /// no constructor with values). A copy so the class path stays as it is: keep the two the same.
    /// </summary>
    private T ReadByRef(ReadContext c, ReadPlan plan, PropReader[] bound, int count, int start, FullPropertyInfo assignedTo)
    {
      int depth = c.Depth;
      c.Enter();
      T result = default(T); // what StructCreator makes (no declared parameterless constructor)
      if (plan.Map || plan.MapUnlessCamelCase && plan.KeysAreNames(c)) // the reader of the source generator: the same loop (see Read)
      {
        if (!Unsafe.As<GeneratedStructCode<T>>(plan.Code).ReadMap(c, ref result, plan, bound, count, plan.GeneratedRead))
          return Restart(c, start, depth, assignedTo);
        c.Depth = depth;
        return result;
      }
      plan.CountByRef();
      int next = 0; // names are usually written in the order of the properties
      for (int t = 0; t < count; t++)
      {
        PropReader prop;
        if (c.Schema)
        {
          if (!c.R.TryReadInt64(out long index))
            return Restart(c, start, depth, assignedTo);
          prop = index >= 0 && index < bound.Length ? bound[index] : null;
        }
        else
        {
          int length = c.R.TryReadStringHeader();
          if (length <= 0 || (length == 1 && c.R.Buf[c.R.Pos] == (byte)'@')) // another kind of key, or a reserved one ("" or "@")
            return Restart(c, start, depth, assignedTo);
          prop = plan.FindByName(c.R.Buf, c.R.Pos, length, ref next);
          c.R.Pos += length;
        }

        if (prop is null)
          c.R.Skip(c.Depth); // not a property of this type (removed, or ignored here)
        else if (prop.GeneratedId < 0 || !Unsafe.As<GeneratedStructCode<T>>(plan.Code).ReadValue(c, ref result, prop.GeneratedId, plan.GeneratedRead)) // the reader of the source generator, the runtime's when it does not read the value
          Unsafe.As<RefPropReader<T>>(prop).Read(c, ref result); // ByRef: the plan's readers (also the bound ones) are all of this type
      }
      c.Depth = depth;
      return result;
    }

    /// <summary>
    /// The loop of <see cref="ReadPositional"/> for a struct by reference, see <see cref="ReadByRef"/>.
    /// </summary>
    private static T ReadPositionalByRef(ReadContext c, ReadPlan plan, PropReader[] props, int items)
    {
      int depth = c.Depth;
      c.Enter();
      T result = default(T);
      if (plan.Positional) // the reader of the source generator: the same loop
        Unsafe.As<GeneratedStructCode<T>>(plan.Code).ReadPositional(c, ref result, props, items, plan.GeneratedRead);
      else
      {
        plan.CountByRef();
        for (int t = 0; t < items; t++)
        {
          if (t >= props.Length || props[t] is null)
            c.R.Skip(c.Depth); // not a property of this type (added by a newer writer, or ignored here)
          else if (c.R.TryReadNil())
            Unsafe.As<RefPropReader<T>>(props[t]).ReadNil(ref result);
          else
            Unsafe.As<RefPropReader<T>>(props[t]).Read(c, ref result);
        }
      }
      c.Depth = depth;
      return result;
    }

    #endregion

    #region Collecting the differences

    /// <summary>
    /// <see cref="Read"/> collecting the differences (<see cref="ReadContext.Differences"/>): a copy, so the usual way has no checks for them. Keep the two the same.
    /// Objects created by the constructor that takes their values (<see cref="ReadPlan.WithValues"/>) are read by LsMsgPack.Core, which reports their class (ObjectConstructor.Arguments).
    /// </summary>
    private T ReadReporting(ReadContext c, int start, FullPropertyInfo assignedTo)
    {
      int count = c.R.TryReadMapHeader();
      if (count < 0)
      {
        int items = c.R.TryReadArrayHeader(); // ObjectLayout.Array
        if (items < 0 || Plan is null || Plan.WithValues != null || Plan.Extended) // extension data: Core keeps and reports what the class does not have (no restart halfway, which would report the first values twice)
          return Slow(c, start, assignedTo);
        return ReadPositionalReporting(c, Plan, items, start, assignedTo);
      }

      ReadPlan plan = null;
      if (count > 0 && c.R.Peek() == 0xA0) // the type id (key "") is written first
      {
        c.R.Pos++;
        Type type = ReadTypeId(c, assignedTo, true);
        if (type is null)
          return Slow(c, start, assignedTo); // also a name that is not found: LsMsgPack.Core reports it
        plan = type == typeof(T) ? Plan : _serializer.GetReadPlan(type);
        if (plan is null || plan.WithValues != null || plan.Extended || !typeof(T).IsAssignableFrom(type)) // LsMsgPack's way refuses a type that is not assignable
          return Slow(c, start, assignedTo);
        if (type != typeof(T) && _serializer.Options._typeGuard != null) // the type guard, before the instance is created (see docs/security.md)
          TypeResolver.ThrowIfNotAllowed(type, typeof(T), assignedTo, _serializer.Options, type);
        count--;

        if (count == 1 && c.R.Pos + 1 < c.R.End &&c.R.Buf[c.R.Pos] == 0xA1 && c.R.Buf[c.R.Pos + 1] == (byte)'@') // ObjectLayout.Array with a type id: { "": typeId, "@": [values] }
        {
          c.R.Pos += 2;
          int items = c.R.TryReadArrayHeader();
          if (items < 0)
            return Slow(c, start, assignedTo);
          return ReadPositionalReporting(c, plan, items, start, assignedTo);
        }
      }
      else
      {
        plan = Plan;
        if (plan is null || plan.WithValues != null || plan.Extended) // abstract or not an object with properties; extension data: Core keeps and reports it
          return Slow(c, start, assignedTo);
      }

      PropReader[] bound = null;
      if (c.Schema && count > 0) // no keys, nothing to bind: a type without serialized members has no schema entry (Core's ValueConverter.ConvertMap creates it without looking)
      {
        bound = c.Bound.Binding(plan);
        if (bound is null)
          return Slow(c, start, assignedTo);
      }

      int depth = c.Depth;
      c.Enter();
      int inner = c.Depth;
      object result = plan.Create(c, start);
      c.Differences.Push(result);
      int parents = c.Differences.Depth;
      int next = 0; // names are usually written in the order of the properties
      int t = 0;
      PropReader prop = null;
      int valueStart = 0;
      while (true) // one exception handler per object (one per property measured 2-3% slower): a value that is skipped continues the loop
      {
        try
        {
          for (; t < count; t++)
          {
            prop = null;
            if (c.Schema)
            {
              if (!c.R.TryReadInt64(out long index))
                return RestartReporting(c, start, depth, assignedTo);
              prop = index >= 0 && index < bound.Length ? bound[index] : null;
              if (prop is null)
                c.Differences.UnknownProperty(result, c.Bound.NameOf(plan, index));
            }
            else
            {
              int length = c.R.TryReadStringHeader();
              if (length <= 0 || (length == 1 && c.R.Buf[c.R.Pos] == (byte)'@')) // another kind of key, or a reserved one ("" or "@")
                return RestartReporting(c, start, depth, assignedTo);
              prop = plan.FindByName(c.R.Buf, c.R.Pos, length, ref next);
              if (prop is null)
                c.Differences.UnknownProperty(result, c.R.Buf, c.R.Pos, length);
              c.R.Pos += length;
            }

            if (prop is null)
              c.R.Skip(c.Depth); // not a property of this type (removed, or ignored here)
            else
            {
              valueStart = c.R.Pos;
              prop.Read(c, result);
            }
          }
          break;
        }
        catch (Exception ex) when (prop != null && c.Differences.SkipInvalidValue(result, prop.Info, ex))
        {
          SkipValue(c, valueStart, inner, parents);
          t++;
        }
      }
      c.Differences.Pop();
      c.Depth = depth;
      if (plan.Finishes) // callbacks (no constructor with values: Core reads those)
        result = plan.Finish(result);
      return (T)result;
    }

    /// <summary>
    /// <see cref="ReadPositional"/> collecting the differences.
    /// </summary>
    private T ReadPositionalReporting(ReadContext c, ReadPlan plan, int items, int start, FullPropertyInfo assignedTo)
    {
      PropReader[] props = plan.Props;
      if (c.Schema && items > 0)
      {
        props = c.Bound.Binding(plan);
        if (props is null) // not in the schema (LsMsgPack takes the properties in its own order)
          return Slow(c, start, assignedTo);
      }

      int depth = c.Depth;
      c.Enter();
      int inner = c.Depth;
      object result = plan.Create(c, start);
      c.Differences.Push(result);
      int parents = c.Differences.Depth;
      int t = 0;
      int valueStart = 0;
      while (true) // one exception handler per object, see ReadReporting
      {
        try
        {
          for (; t < items; t++)
          {
            valueStart = -1;
            if (t >= props.Length || props[t] is null)
            {
              if (c.R.Peek() != 0xC0) // a nil is a value left out (as a key that is not in a map)
              {
                if (t >= props.Length)
                  c.Differences.ExtraValue(result, t);
                else
                  c.Differences.UnknownProperty(result, c.Bound.NameOf(plan, t));
              }
              c.R.Skip(c.Depth); // not a property of this type (added by a newer writer, or ignored here)
            }
            else if (c.R.TryReadNil())
              props[t].ReadNil(result);
            else
            {
              valueStart = c.R.Pos;
              props[t].Read(c, result);
            }
          }
          break;
        }
        catch (Exception ex) when (valueStart >= 0 && c.Differences.SkipInvalidValue(result, props[t].Info, ex))
        {
          SkipValue(c, valueStart, inner, parents);
          t++;
        }
      }
      c.Differences.Pop();
      c.Depth = depth;
      if (plan.Finishes) // callbacks (no constructor with values: Core reads those)
        result = plan.Finish(result);
      return (T)result;
    }

    /// <summary>
    /// A value that could not be converted (read completely, see ReadDifferences.NotConvertedKey) and is skipped (MsgPackOptions.ReadErrors): read again from its start without converting it.
    /// </summary>
    /// <param name="depth">The depth of the object's values</param>
    /// <param name="parents">The objects on the stack of the differences while reading the object's values</param>
    private static void SkipValue(ReadContext c, int valueStart, int depth, int parents)
    {
      c.Differences.RestoreDepth(parents);
      c.Depth = depth;
      c.R.Pos = valueStart;
      c.R.Skip(c.Depth);
    }

    private T RestartReporting(ReadContext c, int start, int depth, FullPropertyInfo assignedTo)
    {
      c.Depth = depth;
      c.Differences.Pop(); // the object is read again
      c.References?.Unregister(start);
      return Slow(c, start, assignedTo);
    }

    #endregion

    private ReadPlan Plan
    {
      get { return _plan ?? (_plan = _serializer.GetReadPlan(typeof(T))); }
    }

    /// <returns>null when the type id is not a plain index or name, or custom type resolvers decide</returns>
    /// <param name="orNull">Null for a name that is not found (otherwise the declared type, as LsMsgPack reads it)</param>
    private Type ReadTypeId(ReadContext c, FullPropertyInfo assignedTo, bool orNull = false)
    {
      if (c.Schema)
      {
        if (!c.R.TryReadInt64(out long id))
          return null;
        return c.Bound.TypeById(id);
      }

      if (_serializer.CustomTypeResolvers || !c.R.TryReadString(out string name) || string.IsNullOrWhiteSpace(name))
        return null;
      return _serializer.ResolveTypeName(name, typeof(T), !orNull);
    }
  }

  /// <summary>
  /// The properties of a type for reading (the ones LsMsgPack sets: FullPropertyInfo.GetSerializedProps).
  /// </summary>
  [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
  public sealed class ReadPlan // public for the generated code (GeneratedObjectCode.ReadMap), which only passes it on
  {
    internal readonly Type Type;
    internal readonly PropReader[] Props;
    private readonly Func<object> _create;

    /// <summary>
    /// The type is created by the constructor that takes its values (see <see cref="ObjectConstructor"/>), null otherwise: <see cref="Create"/> returns the values it collects
    /// (the <see cref="Props"/> read into them), <see cref="ConstructorPlan.Create"/> the object.
    /// </summary>
    internal readonly ConstructorPlan WithValues;

    /// <summary>
    /// The binding to the schema read last (see <see cref="BoundSchema.Binding"/>): a payload usually has the same schema as the previous one.
    /// </summary>
    internal volatile BoundSchema.Cached LastBinding;

    /// <summary>
    /// The binding <see cref="LastBinding"/> replaced: two root types read in turn with a class below both swap them, more go to the schema's table.
    /// </summary>
    internal volatile BoundSchema.Cached PreviousBinding;

    /// <param name="generated">The constructor call of the source generator, null when there is none</param>
    /// <summary>
    /// The reader of the source generator (see LsMsgPackContext), null when there is none: the <see cref="Props"/> with a <see cref="PropReader.GeneratedId"/> are read by it.
    /// </summary>
    /// <remarks>Or a reader compiled at runtime (CompiledReader, see <see cref="Compile"/>), set once after some objects: before <see cref="Positional"/> and <see cref="Map"/>,
    /// which are volatile so a thread that sees them set also sees the code.</remarks>
    internal GeneratedObjectCode Code;
    internal GeneratedReadPlan GeneratedRead;

    /// <summary>
    /// Arrays are read by the generated (or compiled) <see cref="GeneratedObjectCode{T}.ReadPositional"/>.
    /// </summary>
    internal volatile bool Positional;

    /// <summary>
    /// Maps are read by the generated (or compiled) <see cref="GeneratedObjectCode{T}.ReadMap"/>.
    /// </summary>
    internal volatile bool Map;

    /// <summary>
    /// <see cref="Map"/> with <see cref="MsgPackOptions.PropertyNameCaseInsensitive"/>, when every property's name starts with an ASCII capital (the .NET convention): an object whose first key
    /// starts with a lower case letter (camelCase, as the TypeScript client and most JSON writers write) is read by the runtime's loop (<see cref="KeysAreNames"/>). The generated and compiled code read
    /// the keys that are the names straight-line, a key that differs in case only in the loop they hand over to (CompiledReader.Entries, shared by all types): camelCase invoices read
    /// 8.7 -> 11 ms that way, where the runtime's loop is inlined into the caller (the list reader) with the property readers devirtualized. Other keys are the names, or the loop takes over.
    /// </summary>
    internal volatile bool MapUnlessCamelCase;

    /// <summary>
    /// <see cref="MapUnlessCamelCase"/>: the indexed schema (index keys), or the first key does not start with a lower case ASCII letter (a str 8 key, longer than 31 bytes, is not looked at).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool KeysAreNames(ReadContext c)
    {
      if (c.Schema)
        return true;
      LsMsgPack.IO.MsgPackReader r = c.R;
      int pos = r.Pos;
      return pos + 1 >= r.End || (r.Buf[pos] & 0xE0) != 0xA0 || (uint)(r.Buf[pos + 1] - 'a') > 'z' - 'a';
    }

    /// <summary>
    /// The value of <see cref="Map"/> and <see cref="MapUnlessCamelCase"/> for code that reads maps: with <see cref="MsgPackOptions.PropertyNameCaseInsensitive"/> and names that all start with
    /// an ASCII capital, MapUnlessCamelCase.
    /// </summary>
    private bool UnlessCamelCase()
    {
      if (!_caseInsensitive)
        return false;
      for (int t = Props.Length - 1; t >= 0; t--)
      {
        string name = Props[t].Name;
        if (name.Length == 0 || (uint)(name[0] - 'A') > 'Z' - 'A')
          return false;
      }
      return true;
    }

    /// <summary>
    /// The <see cref="Props"/> when they are the generated code's <see cref="GeneratedObjectCode.UnrolledIds"/> (the order the generator predicted) and the names are compared exactly:
    /// its <see cref="GeneratedObjectCode{T}.ReadMap"/> then compares the keys with the names as constants, straight-line (<see cref="GeneratedIO.NamesInOrder"/>). Null otherwise.
    /// </summary>
    internal readonly PropReader[] NamesInOrder;

    /// <summary>
    /// The objects still to read before the reader is compiled (<see cref="Serializer.CompileReadersAfter"/>), 0 when it is not (any more). Not exact with several threads, which is all right
    /// (two threads reaching 0 at once both compile, the last reader is kept).
    /// </summary>
    private int _untilCompiled;
    private readonly Serializer _serializer;
    private readonly FullPropertyInfo[] _infos;

    /// <summary>
    /// A struct created as its default (StructCreator) whose properties are all set by reference (<see cref="RefPropReader{T}"/>):
    /// ObjectReader reads it into a local, without a box (its generated code by reference, <see cref="GeneratedStructCode{T}"/>).
    /// </summary>
    internal readonly bool ByRef;

    /// <summary>
    /// The class keeps the members of the data it does not have (an extension data member, Core's ExtensionDataMember): the loops read it until such a member, then restart the object
    /// in LsMsgPack.Core (<see cref="ObjectReader{T}"/>'s Restart), which keeps them; the reporting paths leave it to Core at once. No generated or compiled code, no struct by reference.
    /// </summary>
    internal readonly bool Extended;

    /// <summary>
    /// The deserialization callbacks of the type (IMsgPackOnDeserializing, IMsgPackOnDeserialized, System.Text.Json's; docs/Callbacks.md), null when it has none:
    /// OnDeserializing is called by <see cref="Create"/> (by <see cref="ConstructorPlan.Construct"/> after a constructor with values), OnDeserialized by <see cref="Finish"/>. No struct by reference
    /// (the callbacks are called on the box that is read).
    /// </summary>
    internal readonly SerializationCallbacks Callbacks;

    /// <summary>
    /// The object read is finished by <see cref="Finish"/>: created by the constructor with values (<see cref="WithValues"/>), or with callbacks. One test per object for both.
    /// </summary>
    internal readonly bool Finishes;

    private readonly bool _caseInsensitive;

    internal bool CaseInsensitive { get { return _caseInsensitive; } }

    /// <summary>
    /// <see cref="MsgPackOptions.PropertyNamingPolicy"/> writes another name than the .NET name for some property: keys that are not the written names are looked up by the .NET names too.
    /// </summary>
    private readonly bool _otherNames;

    /// <summary>
    /// <see cref="_caseInsensitive"/> or <see cref="_otherNames"/>: one test in FindByName (extra code there cost 2-3% on reading names without the options).
    /// </summary>
    private readonly bool _lookFurther;

    /// <summary>
    /// <see cref="MsgPackOptions.PropertyNameCaseInsensitive"/>: the properties whose name equals another one's ignoring case (a key matching them sets none), null without the option.
    /// </summary>
    private readonly bool[] _ambiguous;

    /// <summary>
    /// Every property name is ASCII: keys in ASCII are compared ignoring ASCII case as bytes (the same as <see cref="StringComparison.OrdinalIgnoreCase"/> for ASCII).
    /// </summary>
    private readonly bool _asciiNames;

    internal ReadPlan(Serializer serializer, Type type, FullPropertyInfo[] infos, Func<object> generated)
    {
      Type = type;
      _serializer = serializer;
      _infos = infos;
      _caseInsensitive = serializer.Options._propertyNameCaseInsensitive;
      SerializationRules.ThrowIfUnsupportedFrameworkType(type);
      serializer.ThrowIfTrimmed(type);
      Extended = ExtensionDataMember.Of(type) != null;
      Props = new PropReader[infos.Length];
      ObjectConstructor constructor = ObjectConstructor.Of(type);
      if (constructor.Callbacks != null && constructor.Callbacks.Deserializes)
        Callbacks = constructor.Callbacks;
      if (constructor.CreatesWith(serializer.Options._objectCreation))
        WithValues = new ConstructorPlan(serializer, constructor, infos, Props);
      else
      {
        for (int t = 0; t < infos.Length; t++)
          Props[t] = PropReader.Create(serializer, infos[t]);
      }
      Finishes = WithValues != null || Callbacks != null;
      for (int t = Props.Length - 1; t >= 0; t--)
        _otherNames |= Props[t].DotNetName != null;
      _lookFurther = _caseInsensitive || _otherNames;
      if (_otherNames)
        _nextDotNetNameFirst = NoDotNetNameIsAnotherName();
      if (_caseInsensitive)
      {
        _ambiguous = new bool[Props.Length];
        _asciiNames = true;
        for (int t = Props.Length - 1; t >= 0; t--)
        {
          _asciiNames &= IsAscii(Props[t].Name);
          for (int u = Props.Length - 1; u >= 0; u--)
            _ambiguous[t] |= u != t && string.Equals(Props[t].Name, Props[u].Name, StringComparison.OrdinalIgnoreCase);
          if (!_ambiguous[t])
            Props[t].SetCamelName(CamelCase(Props[t].Name));
        }
      }
      if (WithValues != null) // the code of the source generator sets the properties of an object, which is created after them: not used, a reader is compiled (CompiledReader.CreateWithValues)
      {
        _create = WithValues.Collect;
        for (int t = Props.Length - 1; t >= 0; t--)
          Props[t].CompiledId = t;
        _compiledAt = Collecting; // Create takes CreateCounting, which collects into the context's values of the depth (never registered with ReferenceHandling.Preserve: PreservingReader registers the object made)
        _untilCompiled = _compiledAt;
        if (!Extended && serializer.CompileReadersAfter >= 0)
        {
          if (serializer.CompileReadersAfter == 0)
            Compile();
          else
            _untilCompiled = _compiledAt + serializer.CompileReadersAfter;
        }
        return;
      }
      _create = Creator(type, serializer.Options._objectCreation, generated);

      GeneratedObjectCode code = Extended ? null : serializer.GeneratedCode(type); // its loops restart at an unknown member, the generated ones skip it
      if (code != null && (code.Capabilities & (GeneratedCapabilities.ReadValue | GeneratedCapabilities.ReadMap)) != 0)
      {
        Code = code;
        bool map = (code.Capabilities & GeneratedCapabilities.ReadMap) != 0;
        bool unlessCamelCase = map && UnlessCamelCase();
        Map = map && !unlessCamelCase;
        MapUnlessCamelCase = unlessCamelCase;
        GeneratedRead = serializer.GeneratedReadPlan;
        // Version 1 of the generated code left a nil as the constructor made it: the runtime reads the array layout then
        GeneratedCapabilities positional = GeneratedCapabilities.ReadPositional | GeneratedCapabilities.ReadPositionalNil;
        Positional = (code.Capabilities & positional) == positional;
        for (int t = 0; t < infos.Length; t++)
          Props[t].GeneratedId = Props[t] is PopulatePropReader ? -1 : serializer.ReadMember(code, infos[t]); // the generated code would assign a new instance
        if ((code.Capabilities & GeneratedCapabilities.ReadRuns) != 0)
          GeneratedRead = new GeneratedReadPlan(GeneratedRead, serializer, type, code, Props, infos, serializer.PredictedPositions(code, infos));
        if (map && serializer.InUnrolledOrder(code, infos)) // also ignoring case: only keys that are the names are read straight-line, the loop matches the others (FindOrMatchIgnoringCase)
          NamesInOrder = Props;
      }
      if (type.IsValueType && !Extended && Callbacks is null && _create.Target is ICreator creator && creator.GetType().IsGenericType && creator.GetType().GetGenericTypeDefinition() == typeof(StructCreator<>))
      {
        bool byRef = true;
        for (int t = Props.Length - 1; t >= 0; t--)
          byRef &= Props[t].ByRef; // a struct declares all its properties: each is a RefPropReader of this type
        ByRef = byRef;
      }
      if (Callbacks != null && (Callbacks.Has & SerializationCallbacks.Kinds.Deserializing) != 0)
        _create = WithDeserializing(_create, Callbacks);

      for (int t = Props.Length - 1; t >= 0; t--)
        Props[t].CompiledId = t;
      if (serializer.PreserveReferences && !type.IsValueType) // structs are never referred to
        _compiledAt = Preserving;
      _untilCompiled = _compiledAt;
      if (Code is null && !Extended && serializer.CompileReadersAfter >= 0) // not with generated code: it is used
      {
        if (serializer.CompileReadersAfter == 0)
          Compile();
        else
          _untilCompiled = _compiledAt + serializer.CompileReadersAfter;
      }
    }

    /// <param name="start">Where the object's value starts (<see cref="ReferenceHandling.Preserve"/> registers it there before its values: a cycle back to it resolves)</param>
    internal object Create(ReadContext c, int start)
    {
      if (_untilCompiled > 0 || c.IntoAt == start) // also with ReferenceHandling.Preserve (Preserving): no test of its own here; an existing object to read into (Populate)
        return CreateCounting(c, start);
      return _create();
    }

    /// <summary>
    /// An object not read from a payload (LsMsgPack.Data's row mapper: never a reference, nothing registered).
    /// </summary>
    internal object Create()
    {
      if (_untilCompiled > _compiledAt)
        CountRead();
      return _create();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private object CreateCounting(ReadContext c, int start)
    {
      if (c.IntoAt == start && c.Into != null)
        return Existing(c, start);
      if (_untilCompiled > _compiledAt)
        CountRead();
      if (WithValues != null)
        return WithValues.Collect(c);
      object created = _create();
      if (_compiledAt != 0) // ReferenceHandling.Preserve (a plan with WithValues returned above: the object is made after its values, registered then by PreservingReader)
        c.References?.Register(start, created);
      return created;
    }

    /// <summary>
    /// <see cref="_untilCompiled"/> once the reader is compiled, or when it never is: 0, or <see cref="Preserving"/> with <see cref="ReferenceHandling.Preserve"/>, so <see cref="Create(ReadContext, int)"/>
    /// keeps taking <see cref="CreateCounting"/>, which registers the object, while the compiled reader reads its values.
    /// </summary>
    private readonly int _compiledAt;

    private const int Preserving = 1 << 30;

    /// <summary>
    /// <see cref="_compiledAt"/> of a plan created by the constructor with values (<see cref="WithValues"/>): <see cref="Create(ReadContext, int)"/> always takes <see cref="CreateCounting"/>.
    /// </summary>
    private const int Collecting = 1 << 30;

    /// <summary>
    /// The existing object the value is read into (<see cref="ReadContext.Into"/>, docs/Populate.md) instead of a new one: registered and called back as a new one.
    /// </summary>
    /// <exception cref="MsgPackException">The object is not of this plan's type (the data names another class), or the type is created by its constructor taking the values</exception>
    private object Existing(ReadContext c, int start)
    {
      object into = c.Into;
      if (WithValues != null || !Type.IsInstanceOfType(into))
        throw ReadDifferences.NotConverted(c.ConversionSettings(), new MsgPackException($"The value cannot be read into the existing {into.GetType().Name}: "
          + (WithValues != null ? $"{Type.Name} is created by its constructor taking the values." : $"the data has a {Type.Name}.")));
      if (_compiledAt != 0) // ReferenceHandling.Preserve
        c.References?.Register(start, into);
      Callbacks?.OnDeserializing(into);
      return into;
    }

    private static Func<object> WithDeserializing(Func<object> create, SerializationCallbacks callbacks)
    {
      return () =>
      {
        object result = create();
        callbacks.OnDeserializing(result); // a struct: its box, which is read
        return result;
      };
    }

    /// <summary>
    /// <see cref="Finishes"/>: the object created by the constructor with values (<see cref="ConstructorPlan.Create"/>), then OnDeserialized.
    /// </summary>
    /// <param name="result">What <see cref="Create"/> returned, with the values read</param>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal object Finish(object result)
    {
      if (WithValues != null)
      {
        ConstructorValues values = (ConstructorValues)result;
        result = values.Created ?? WithValues.Construct(values);
        values.Created = null; // reused for the next object at this depth (ReadContext.ValuesAtDepth): nothing read is kept alive by the context
        values.Values = null;
      }
      Callbacks?.OnDeserialized(result);
      return result;
    }

    /// <summary>
    /// Counts a struct read by reference by the runtime's readers (the others are counted when they are created, <see cref="Create"/>).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void CountByRef()
    {
      if (_untilCompiled > 0)
        CountRead();
    }

    /// <summary>
    /// Counts an object read by the runtime's readers, and compiles the reader of the plan after <see cref="Serializer.CompileReadersAfter"/> of them, on the thread pool
    /// (as the writers, see ObjectPlan.CompileInBackground): the runtime's readers read until it is set.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void CountRead()
    {
      if (--_untilCompiled == _compiledAt)
        ThreadPool.UnsafeQueueUserWorkItem(plan => ((ReadPlan)plan).Compile(), this); // no ExecutionContext: nothing of the caller's (AsyncLocal values) is needed or kept
    }

    /// <summary>
    /// Compiles the reader of this plan (CompiledReader) and sets it; stays with the runtime's readers when it cannot. Two threads may both compile, the last one is kept.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void Compile()
    {
      _untilCompiled = _compiledAt;
#if NET5_0_OR_GREATER
      if (!RuntimeFeature.IsDynamicCodeSupported) // never true here (CompiledWriter.Supported), but a constant for NativeAOT: it then leaves out the expression compiler
        return;
#endif
      try
      {
        GeneratedObjectCode code = WithValues != null ? CompiledReader.CreateWithValues(_serializer, Type, _infos, Props, WithValues) : CompiledReader.Create(_serializer, Type, _infos, Props);
        if (code is null)
          return;
        GeneratedRead = _serializer.GeneratedReadPlan;
        Code = code;
        Positional = true; // volatile: after the code
        bool unlessCamelCase = UnlessCamelCase(); // also ignoring case: the compiled code takes the keys that are the names, the first other key goes to the runtime's loop (FindByName)
        Map = !unlessCamelCase;
        MapUnlessCamelCase = unlessCamelCase;
      }
      catch (Exception) // a type or runtime the expressions do not handle: the runtime's readers read it, as before (CompiledReaderTests check that the readers are used)
      {
      }
    }

    internal PropReader FindByName(byte[] buffer, int offset, int length, ref int next)
    {
      PropReader[] props = Props;
      if (next < props.Length && props[next].NameIs(buffer, offset, length))
        return props[next++];
      if (_lookFurther)
        return _otherNames ? FindOtherName(buffer, offset, length, ref next) : FindOrMatchIgnoringCase(buffer, offset, length, ref next);
      return Search(buffer, offset, length, ref next);
    }

    /// <summary>
    /// <see cref="FindOtherName"/> may take the next property's .NET name before the written names: no .NET name is another property's written name (ignoring case with
    /// <see cref="MsgPackOptions.PropertyNameCaseInsensitive"/>, as FindOrMatchIgnoringCase compares), so the searches before it would find the same property or none.
    /// An invoice with .NET names read by a serializer with camelCase names: 9.9 -> 5.6 us (with the written names 2.5 us: the compiled code leaves the object to the runtime's loop at the first key).
    /// </summary>
    private readonly bool _nextDotNetNameFirst;

    private bool NoDotNetNameIsAnotherName()
    {
      StringComparison comparison = _caseInsensitive ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
      PropReader[] props = Props;
      for (int t = props.Length - 1; t >= 0; t--)
      {
        if (props[t].DotNetName is null)
          continue;
        for (int u = props.Length - 1; u >= 0; u--)
          if (u != t && (string.Equals(props[t].DotNetName, props[u].Name, comparison) || string.Equals(props[t].DotNetName, props[u].DotNetName, comparison)))
            return false;
      }
      return true;
    }

    /// <summary>
    /// FindByName with <see cref="MsgPackOptions.PropertyNamingPolicy"/> when a property's .NET name is not its written name (apart, so FindByName stays small): the written names,
    /// then the .NET names (data of writers without the policy), then with <see cref="MsgPackOptions.PropertyNameCaseInsensitive"/> ignoring case (written names, then .NET names).
    /// </summary>
    private PropReader FindOtherName(byte[] buffer, int offset, int length, ref int next)
    {
      if (_nextDotNetNameFirst && next < Props.Length && Props[next].DotNetNameIs(buffer, offset, length))
        return Props[next++]; // data of a writer without the policy, in the order of the properties
      PropReader found = _caseInsensitive ? FindOrMatchIgnoringCase(buffer, offset, length, ref next) : Search(buffer, offset, length, ref next);
      if (found != null)
        return found;
      PropReader[] props = Props;
      for (int t = 0; t < props.Length; t++)
      {
        if (props[t].DotNetNameIs(buffer, offset, length))
        {
          next = t + 1;
          return props[t];
        }
      }
      if (!_caseInsensitive)
        return null;
      string name = MsgPackOptions.StringEncoding.GetString(buffer, offset, length);
      for (int t = props.Length - 1; t >= 0; t--)
      {
        if (props[t].DotNetName is null || !string.Equals(props[t].DotNetName, name, StringComparison.OrdinalIgnoreCase))
          continue;
        if (found != null)
          return null; // several (as FindIgnoringCase)
        found = props[t];
      }
      return found;
    }

    /// <summary>
    /// FindByName after the next property did not have the name (apart, so FindByName stays small). The names are unique, so the order only decides the speed:
    /// forward from the next property first, as the values FilterDefaultValues leaves out skip properties (from the last property backwards, a class of 120 properties
    /// with 4 values left out read 1.6x slower).
    /// </summary>
    private PropReader Search(byte[] buffer, int offset, int length, ref int next)
    {
      PropReader[] props = Props;
      for (int t = next + 1; t < props.Length; t++)
      {
        if (props[t].NameIs(buffer, offset, length))
        {
          next = t + 1;
          return props[t];
        }
      }
      int end = next < props.Length ? next : props.Length;
      for (int t = 0; t < end; t++)
      {
        if (props[t].NameIs(buffer, offset, length))
        {
          next = t + 1;
          return props[t];
        }
      }
      return null;
    }

    /// <summary>
    /// FindByName with <see cref="MsgPackOptions.PropertyNameCaseInsensitive"/> (apart, so FindByName stays as small as without it), after the next property did not have the name:
    /// the next property's camelCase name or the next property ignoring case (camelCase keys in the order of the properties), the exact and camelCase names,
    /// then ignoring case: ASCII keys and names as bytes, anything else as strings. The camelCase names compared as bytes (also in the scan, which follows every left out key):
    /// the invoices with camelCase keys read in 8.1 instead of 10.1-11.4 ms (exact names 7.2 ms), with the next property only 9.3-10.6 ms.
    /// </summary>
    private PropReader FindOrMatchIgnoringCase(byte[] buffer, int offset, int length, ref int next)
    {
      PropReader[] props = Props;
      if (next < props.Length && props[next].CamelNameIs(buffer, offset, length))
        return props[next++]; // no other property equals the key ignoring case (see SetCamelName), so none has it as its name
      if (next < props.Length && length > 0 && props[next].FirstDiffersInCase(buffer[offset]) && _asciiNames && !_ambiguous[next] && props[next].NameIsIgnoringAsciiCase(buffer, offset, length))
        return props[next++]; // no other property equals the key ignoring case, so none has it as its name

      for (int t = next + 1; t < props.Length; t++) // forward from the next property first (see FindByName)
      {
        if (props[t].NameIs(buffer, offset, length) || props[t].CamelNameIs(buffer, offset, length)) // the camelCase name: no other property has it ignoring case
        {
          next = t + 1;
          return props[t];
        }
      }
      int end = next < props.Length ? next : props.Length; // the next property's name and camelCase name were compared
      for (int t = 0; t < end; t++)
      {
        if (props[t].NameIs(buffer, offset, length) || props[t].CamelNameIs(buffer, offset, length))
        {
          next = t + 1;
          return props[t];
        }
      }

      if (!_asciiNames || !IsAscii(buffer, offset, length))
        return FindIgnoringCase(MsgPackOptions.StringEncoding.GetString(buffer, offset, length));
      for (int t = props.Length - 1; t >= 0; t--)
      {
        if (props[t].NameIsIgnoringAsciiCase(buffer, offset, length))
        {
          if (_ambiguous[t])
            return null;
          next = t + 1;
          return props[t];
        }
      }
      return null;
    }

    /// <summary>
    /// JsonNamingPolicy.CamelCase.ConvertName (the TypeScript client's default, names.ts) for ASCII letters: the upper case letters at the start become lower case,
    /// except the last of them when a lower case letter follows (InvoiceDate: invoiceDate, ID: id, IOStream: ioStream). A name it converts otherwise (other letters) only misses the comparison as bytes.
    /// </summary>
    private static string CamelCase(string name)
    {
      if (name.Length == 0 || !IsAsciiUpper(name[0]))
        return name;
      char[] chars = name.ToCharArray();
      for (int t = 0; t < chars.Length; t++)
      {
        if (t == 1 && !IsAsciiUpper(chars[t]))
          break;
        if (t > 0 && t + 1 < chars.Length && !IsAsciiUpper(chars[t + 1]))
        {
          if (chars[t + 1] == ' ')
            chars[t] = (char)(chars[t] | 0x20);
          break;
        }
        chars[t] = (char)(chars[t] | 0x20);
      }
      return new string(chars);
    }

    private static bool IsAsciiUpper(char c)
    {
      return (uint)(c - 'A') <= 'Z' - 'A';
    }

    private static bool IsAscii(string name)
    {
      for (int t = name.Length - 1; t >= 0; t--)
        if (name[t] >= 0x80)
          return false;
      return true;
    }

    private static bool IsAscii(byte[] buffer, int offset, int length)
    {
      for (int t = offset + length - 1; t >= offset; t--)
        if (buffer[t] >= 0x80)
          return false;
      return true;
    }

    /// <summary>
    /// <see cref="MsgPackOptions.PropertyNameCaseInsensitive"/>, for a name that is not a property's: the one property whose name equals it ignoring case, null when none or several do.
    /// </summary>
    private PropReader FindIgnoringCase(string name)
    {
      PropReader found = null;
      for (int t = Props.Length - 1; t >= 0; t--)
      {
        if (!string.Equals(Props[t].Name, name, StringComparison.OrdinalIgnoreCase))
          continue;
        if (found != null)
          return null;
        found = Props[t];
      }
      return found;
    }

    internal PropReader FindByName(string name)
    {
      for (int t = 0; t < Props.Length; t++)
        if (Props[t].Name == name)
          return Props[t];
      return null;
    }

    /// <summary>
    /// <see cref="MsgPackOptions.PropertyNamingPolicy"/>: the property whose .NET name this is when the policy writes it otherwise, null for none.
    /// </summary>
    internal PropReader FindByDotNetName(string name)
    {
      for (int t = 0; t < Props.Length; t++)
        if (Props[t].DotNetName == name)
          return Props[t];
      return null;
    }

    internal bool OtherNames { get { return _otherNames; } }

    /// <summary>
    /// Creates the instances as <see cref="MsgPackOptions.ObjectCreation"/> says (decided once per type, the options of a serializer do not change).
    /// </summary>
    [UnconditionalSuppressMessage("Trimming", "IL2070", Justification = TrimReasons.Fallback)]
    [UnconditionalSuppressMessage("Trimming", "IL2071", Justification = TrimReasons.Fallback)] // new() of Creator<T> and StructCreator<T> (reported by the .NET 10 tools): the constructor was just looked up
    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = TrimReasons.Fallback)]
    private static Func<object> Creator(Type type, ObjectCreation creation, Func<object> generated)
    {
      if (creation == ObjectCreation.Uninitialized)
        return () => Instances.Uninitialized(type);

      if (generated != null) // the parameterless constructor (an exception of the constructor is passed on as it is)
        return generated;

      if (type.IsValueType && type.GetConstructor(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, Type.EmptyTypes, null) is null) // a struct without a declared parameterless constructor: its default, boxed (as Activator.CreateInstance makes it)
      {
        try
        {
          return ((ICreator)Activator.CreateInstance(typeof(StructCreator<>).MakeGenericType(type))).Create;
        }
        catch (Exception) // e.g. a runtime that cannot create the generic type
        {
        }
      }
      else if (type.GetConstructor(Type.EmptyTypes) != null)
      {
        try
        {
          return ((ICreator)Activator.CreateInstance(typeof(Creator<>).MakeGenericType(type))).Create;
        }
        catch (Exception) // e.g. a runtime that cannot create the generic type
        {
        }
      }
      return () => Instances.Create(type, creation); // a non-public constructor, or none (uninitialized, or refused with ObjectCreation.Constructor)
    }
  }

  internal interface ICreator
  {
    object Create();
  }

  /// <summary>
  /// The box a struct without a declared parameterless constructor is read into (see ObjectReader).
  /// </summary>
  internal sealed class StructCreator<T> : ICreator where T : struct
  {
    public object Create()
    {
      return default(T);
    }
  }

  /// <summary>
  /// Creates instances with the parameterless constructor. <c>new T()</c> of a reference type is Activator.CreateInstance (about 18 ns on .NET 8), once a type has been created
  /// <see cref="PropertyAccessor.CompileAfterCalls"/> times a compiled delegate takes over (about 11 ns, the allocation), when the runtime supports dynamic code (see <see cref="PropertyAccessor.CanCompile"/>).
  /// </summary>
  internal sealed class Creator<T> : ICreator where T : new()
  {
    private Func<object> _compiled;
    private int _calls;

    public object Create()
    {
      Func<object> compiled = _compiled;
      if (compiled != null)
        return compiled(); // an exception of the constructor is passed on as it is
      if (Interlocked.Increment(ref _calls) == PropertyAccessor.CompileAfterCalls)
        _compiled = Compile();
      try
      {
        return new T();
      }
      catch (TargetInvocationException ex) when (ex.InnerException != null) // new T() is Activator.CreateInstance<T>(), which wraps the exception of the constructor: pass it on as it is (as LsMsgPack and the compiled delegate)
      {
        ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
        throw; // not reached
      }
    }

    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "Only when the runtime supports dynamic code (PropertyAccessor.CanCompile), a failure keeps new T().")]
    private static Func<object> Compile()
    {
#if NETSTANDARD2_1_OR_GREATER || NET5_0_OR_GREATER
      if (!PropertyAccessor.CanCompile)
        return null;
      try
      {
        DynamicMethod method = new DynamicMethod("Create" + typeof(T).Name, typeof(object), Type.EmptyTypes, typeof(T).Module, true);
        ILGenerator il = method.GetILGenerator();
        il.Emit(OpCodes.Newobj, typeof(T).GetConstructor(Type.EmptyTypes));
        il.Emit(OpCodes.Ret);
        return (Func<object>)method.CreateDelegate(typeof(Func<object>));
      }
      catch (Exception) // e.g. a runtime that does not allow it after all, keep new T()
      {
        return null;
      }
#else
      return null; // .NET Standard 2.0 has no DynamicMethod (and compiling an expression costs milliseconds)
#endif
    }
  }

  /// <summary>
  /// Reads the value of one property and sets it.
  /// </summary>
  /// <para>Public for the code of the source generator (see LsMsgPack.LsMsgPackContext): may change between releases.</para>
  [EditorBrowsable(EditorBrowsableState.Never)]
  public abstract class PropReader
  {
    internal readonly string Name;
    internal readonly FullPropertyInfo Info;
    private readonly byte[] _nameBytes;

    /// <summary>
    /// The member of the generated reader of the type (<see cref="GeneratedObjectCode{T}.ReadValue"/>), -1 when the runtime reads it.
    /// </summary>
    public int GeneratedId { get; internal set; } = -1;

    /// <summary>
    /// The position of the property in its plan (<see cref="ReadPlan.Props"/>): the member of a reader compiled at runtime (CompiledReader). Apart from <see cref="GeneratedId"/>,
    /// which says that the plan's <see cref="ReadPlan.Code"/> reads the value by a call (ObjectReader's loops), and is set with the plan.
    /// </summary>
    internal int CompiledId;

    internal PropReader(FullPropertyInfo info)
    {
      Info = info;
      Name = info.WrittenName ?? info.Name;
      _nameBytes = MsgPackOptions.StringEncoding.GetBytes(Name);
      if (info.Name != null && !string.Equals(Name, info.Name, StringComparison.Ordinal))
      {
        DotNetName = info.Name;
        _dotNetBytes = MsgPackOptions.StringEncoding.GetBytes(info.Name);
      }
    }

    /// <summary>
    /// <see cref="MsgPackOptions.PropertyNamingPolicy"/>: the .NET name when the policy writes another one (read as a second name, data of writers without the policy), otherwise null.
    /// </summary>
    internal readonly string DotNetName;
    private readonly byte[] _dotNetBytes;

    internal bool DotNetNameIs(byte[] buffer, int offset, int length)
    {
      byte[] name = _dotNetBytes;
      return name != null && name.Length == length && new ReadOnlySpan<byte>(buffer, offset, length).SequenceEqual(name);
    }

    /// <summary>
    /// The name as UTF-8, what <see cref="NameIs"/> compares the keys with (the compiled readers of maps keyed by names compare it as constants).
    /// </summary>
    internal byte[] NameBytes { get { return _nameBytes; } }

    internal bool NameIs(byte[] buffer, int offset, int length)
    {
      byte[] name = _nameBytes;
      return name.Length == length && new ReadOnlySpan<byte>(buffer, offset, length).SequenceEqual(name);
    }

    /// <summary>
    /// <see cref="MsgPackOptions.PropertyNameCaseInsensitive"/>: the name in camelCase when it differs from the name and no other property has the name ignoring case
    /// (so a key with these bytes sets this property, compared as bytes before the comparison ignoring case), otherwise null.
    /// </summary>
    private byte[] _camelBytes;

    internal void SetCamelName(string camel)
    {
      _camelBytes = camel == Name ? null : MsgPackOptions.StringEncoding.GetBytes(camel);
    }

    internal bool CamelNameIs(byte[] buffer, int offset, int length)
    {
      byte[] name = _camelBytes;
      return name != null && name.Length == length && new ReadOnlySpan<byte>(buffer, offset, length).SequenceEqual(name);
    }

    /// <summary>
    /// The first byte of the key is the first letter of the name in the other case (one check before NameIsIgnoringAsciiCase, keys that are left out make the next property another one).
    /// </summary>
    internal bool FirstDiffersInCase(byte first)
    {
      byte[] name = _nameBytes;
      return name.Length > 0 && (first ^ name[0]) == 0x20 && (uint)((first | 0x20) - 'a') <= 'z' - 'a';
    }

    /// <summary>
    /// The name (ASCII) equals the key ignoring ASCII case, false for a key that is not ASCII (see ReadPlan.FindIgnoringCase).
    /// </summary>
    internal bool NameIsIgnoringAsciiCase(byte[] buffer, int offset, int length)
    {
      byte[] name = _nameBytes;
      if (name.Length != length)
        return false;
      for (int t = 0; t < length; t++)
      {
        int a = buffer[offset + t], b = name[t];
        if (a != b && ((a | 0x20) != (b | 0x20) || (uint)((a | 0x20) - 'a') > 'z' - 'a')) // the same letter in the other case
          return false;
      }
      return true;
    }

    /// <summary>
    /// Reads the value at the reader's position as the runtime does (converted when its format is not the expected one) and sets it.
    /// </summary>
    public abstract void Read(ReadContext c, object target);

    /// <summary>
    /// Sets the value of a nil in the array layout (the nil is read): what the writer leaves out (FullPropertyInfo.NilValue: null, the default of the type or the value of [DefaultValue]).
    /// Called by ObjectReader.ReadPositional and the generated code (version 2).
    /// </summary>
    public abstract void ReadNil(object target);

    /// <summary>
    /// Sets a value that was read before the object was created (see <see cref="ConstructorPlan"/>).
    /// </summary>
    internal virtual void SetBoxed(object target, object value)
    {
      Info.SetValue(target, value);
    }

    /// <summary>
    /// A <see cref="RefPropReader{T}"/>: sets the property of a struct by reference.
    /// </summary>
    internal virtual bool ByRef
    {
      get { return false; }
    }

    /// <summary>
    /// What <see cref="ReadNil"/> sets, typed.
    /// </summary>
    internal static TValue NilOf<TValue>(Serializer serializer, FullPropertyInfo info)
    {
      object nil = info.NilValue(serializer.Options);
      return nil is null ? default(TValue) : (TValue)nil;
    }

    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "Only when the runtime supports dynamic code (CanBindDelegates), a failure falls back to reflection.")]
    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = TrimReasons.Fallback)] // StructPropReader's struct constraint (for BoxedValue.Ref) asks for a parameterless constructor, none is called
    [UnconditionalSuppressMessage("Trimming", "IL2076", Justification = TrimReasons.Fallback)] // the same, as the .NET 10 tools report it
    internal static PropReader Create(Serializer serializer, FullPropertyInfo info)
    {
      if (info.Member != null)
      {
        MemberPopulation population = Population.Of(info, serializer.Options); // docs/Populate.md
        if (population == MemberPopulation.Into || population == MemberPopulation.Fill)
          return new PopulatePropReader(serializer, info, population, Population.IsGetOnly(info) ? null : SetterOf(serializer, info));
        if (population == MemberPopulation.Skip)
          return ComputedReader(serializer, info, info.Member.DeclaringType);
      }
      return SetterOf(serializer, info);
    }

    /// <summary>
    /// The reader of a member that takes the value read (or skips it, or fills its collection without a setter).
    /// </summary>
    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "Only when the runtime supports dynamic code (CanBindDelegates), a failure falls back to reflection.")]
    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = TrimReasons.Fallback)]
    [UnconditionalSuppressMessage("Trimming", "IL2076", Justification = TrimReasons.Fallback)]
    private static PropReader SetterOf(Serializer serializer, FullPropertyInfo info)
    {
      PropertyInfo property = info.PropertyInfo;
      if (info.IsComputed) // written only (a collection without a setter is filled by its accessor, see BoxedPropReader)
        return ComputedReader(serializer, info, info.Member.DeclaringType);
      if (property is null)
        return CreateForField(serializer, info, info.FieldInfo);

      PropReader generated = serializer.GeneratedProperty(property)?.CreateReader(serializer, info); // the setter of the source generator
      if (generated != null)
        return generated;

      MethodInfo set = property.GetSetMethod(true);
      if (set != null && !set.IsStatic && !property.DeclaringType.ContainsGenericParameters && serializer.CanBindDelegates)
      {
        try
        {
          Type readerType = (property.DeclaringType.IsValueType ? typeof(StructPropReader<,>) : typeof(PropReader<,>)).MakeGenericType(property.DeclaringType, property.PropertyType);
          return (PropReader)Activator.CreateInstance(readerType, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public, null, new object[] { serializer, info, set }, null);
        }
        catch (Exception) // use reflection
        {
        }
      }
      else if (set != null && !set.IsStatic && Writing.PropWriter.SharesCode(property.DeclaringType, property.PropertyType)) // NativeAOT: classes share the code (see there)
      {
        PropReader shared = Writing.PropWriter.Shared(serializer, typeof(PropReader<,>), new[] { property.DeclaringType, property.PropertyType }, serializer, info, set) as PropReader;
        if (shared != null)
          return shared;
      }
      else if (set != null && !set.IsStatic && Writing.PropWriter.SharesValueCode(property.DeclaringType, property.PropertyType, out Type read)) // the usual value types, enums as their numbers
      {
        ValueReader reader = read == property.PropertyType ? null : serializer.EnumNumberReader(info, read); // null too when something else reads the enum
        PropReader shared = null;
        if (reader != null)
          shared = Writing.PropWriter.Shared(serializer, typeof(PropReader<,>), new[] { property.DeclaringType, read }, serializer, info, set, reader) as PropReader;
        else if (read == property.PropertyType)
          shared = Writing.PropWriter.Shared(serializer, typeof(PropReader<,>), new[] { property.DeclaringType, read }, serializer, info, set) as PropReader;
        if (shared != null)
          return shared;
      }
      return new BoxedPropReader(serializer, info);
    }

    /// <summary>
    /// A field: set by the setter of the source generator, or a typed delegate compiled from an expression when the plan is built (not after some uses: PGO then profiles the final code), as a property's setter is bound.
    /// A readonly field (a collection that is filled, or one a constructor takes) through its accessor, as a property without a setter.
    /// </summary>
    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "Only when the runtime supports dynamic code (CanBindDelegates), a failure falls back to reflection.")]
    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = TrimReasons.Fallback)] // as Create
    [UnconditionalSuppressMessage("Trimming", "IL2076", Justification = TrimReasons.Fallback)]
    private static PropReader CreateForField(Serializer serializer, FullPropertyInfo info, FieldInfo field)
    {
      if (!field.IsInitOnly)
      {
        PropReader generated = serializer.GeneratedProperty(field)?.CreateReader(serializer, info);
        if (generated != null)
          return generated;
      }
      Type declaring = field.DeclaringType;
      if (!field.IsInitOnly && !field.IsStatic && !declaring.ContainsGenericParameters && serializer.CanBindDelegates)
      {
        try
        {
          Type readerType = (declaring.IsValueType ? typeof(StructPropReader<,>) : typeof(PropReader<,>)).MakeGenericType(declaring, field.FieldType);
          return (PropReader)Activator.CreateInstance(readerType, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public, null, new object[] { serializer, info, field }, null);
        }
        catch (Exception) // e.g. a runtime that cannot create the generic type or compile the expression, use reflection
        {
        }
      }
      return new BoxedPropReader(serializer, info);
    }

    /// <summary>
    /// A struct's computed property is skipped by reference too (see ReadPlan.ByRef).
    /// </summary>
    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "Only when the runtime supports dynamic code (CanBindDelegates), a failure skips it boxed.")]
    private static PropReader ComputedReader(Serializer serializer, FullPropertyInfo info, Type declaringType)
    {
      if (declaringType.IsValueType && serializer.Generated(declaringType) is IGeneratedInstantiations generated
        && generated.Instantiate(typeof(StructComputedPropReader<>), info) is PropReader instantiated) // the source generator's (also without dynamic code)
        return instantiated;
      if (declaringType.IsValueType && !declaringType.ContainsGenericParameters && serializer.CanBindDelegates)
      {
        try
        {
          return (PropReader)Activator.CreateInstance(typeof(StructComputedPropReader<>).MakeGenericType(declaringType), info);
        }
        catch (Exception) // e.g. a runtime that cannot create the generic type
        {
        }
      }
      return new ComputedPropReader(info);
    }
  }

  /// <summary>
  /// Sets a property of a struct of type <typeparamref name="T"/> by reference (see ObjectReader.ReadByRef). Without a struct constraint, so ObjectReader can call it.
  /// </summary>
  internal abstract class RefPropReader<T> : PropReader
  {
    internal RefPropReader(FullPropertyInfo info) : base(info)
    {
    }

    internal sealed override bool ByRef
    {
      get { return true; }
    }

    /// <inheritdoc cref="PropReader.Read"/>
    internal abstract void Read(ReadContext c, ref T target);

    /// <inheritdoc cref="PropReader.ReadNil"/>
    internal abstract void ReadNil(ref T target);
  }

  internal sealed class PropReader<TTarget, TValue> : PropReader where TTarget : class
  {
    private readonly Serializer _serializer;
    private readonly Action<TTarget, TValue> _set;
    private readonly TValue _nil;
    private ValueReader<TValue> _reader;

    public PropReader(Serializer serializer, FullPropertyInfo info, MethodInfo set) : base(info)
    {
      _serializer = serializer;
      _set = (Action<TTarget, TValue>)Delegate.CreateDelegate(typeof(Action<TTarget, TValue>), set);
      _nil = NilOf<TValue>(serializer, info);
    }

    /// <param name="set">Of an enum property, <typeparamref name="TValue"/> is its underlying type (<see cref="Writing.PropWriter.SharesValueCode"/>)</param>
    /// <param name="reader">Reads the enum as its number</param>
    public PropReader(Serializer serializer, FullPropertyInfo info, MethodInfo set, ValueReader<TValue> reader) : this(serializer, info, set)
    {
      _reader = reader;
    }

    /// <param name="field">Set by a delegate compiled from an expression (not readonly)</param>
    public PropReader(Serializer serializer, FullPropertyInfo info, FieldInfo field) : this(serializer, info, FieldDelegates.Setter<TTarget, TValue>(field))
    {
    }

    /// <param name="set">The setter of the source generator</param>
    internal PropReader(Serializer serializer, FullPropertyInfo info, Action<TTarget, TValue> set) : base(info)
    {
      _serializer = serializer;
      _set = set;
      _nil = NilOf<TValue>(serializer, info);
    }


    public override void Read(ReadContext c, object target)
    {
      ValueReader<TValue> reader = _reader ?? (_reader = _serializer.ReaderFor<TValue>(Info)); // the member's own converter, if any
      _set(Unsafe.As<TTarget>(target), reader.Read(c, Info)); // an instance of the plan's type: no cast, which in shared generic code is a lookup per property
    }

    public override void ReadNil(object target)
    {
      _set(Unsafe.As<TTarget>(target), _nil);
    }

    internal override void SetBoxed(object target, object value)
    {
      _set((TTarget)target, value is null ? default(TValue) : (TValue)value);
    }
  }

  /// <summary>
  /// A property of a struct set through a typed delegate by reference (in a local, see ObjectReader.ReadByRef, or in the box the plan created), the value is not boxed.
  /// </summary>
  internal sealed class StructPropReader<TTarget, TValue> : RefPropReader<TTarget> where TTarget : struct
  {
    private readonly Serializer _serializer;
    private readonly StructSetter<TTarget, TValue> _set;
    private readonly TValue _nil;
    private ValueReader<TValue> _reader;

    /// <param name="set">Bound as an open instance delegate: its first parameter is the struct by reference</param>
    public StructPropReader(Serializer serializer, FullPropertyInfo info, MethodInfo set) : base(info)
    {
      _serializer = serializer;
      _set = (StructSetter<TTarget, TValue>)Delegate.CreateDelegate(typeof(StructSetter<TTarget, TValue>), set);
      _nil = NilOf<TValue>(serializer, info);
    }

    /// <param name="field">Set by reference by a delegate compiled from an expression (not readonly)</param>
    public StructPropReader(Serializer serializer, FullPropertyInfo info, FieldInfo field) : this(serializer, info, FieldDelegates.StructSetter<TTarget, TValue>(field))
    {
    }

    /// <param name="set">The setter of the source generator</param>
    internal StructPropReader(Serializer serializer, FullPropertyInfo info, StructSetter<TTarget, TValue> set) : base(info)
    {
      _serializer = serializer;
      _set = set;
      _nil = NilOf<TValue>(serializer, info);
    }

    public override void Read(ReadContext c, object target)
    {
      Read(c, ref BoxedValue.Ref<TTarget>(target));
    }

    internal override void Read(ReadContext c, ref TTarget target)
    {
      ValueReader<TValue> reader = _reader ?? (_reader = _serializer.ReaderFor<TValue>(Info)); // the member's own converter, if any
      _set(ref target, reader.Read(c, Info)); // the value is read before the setter runs (a nested value of the same struct type has a local or box of its own)
    }

    public override void ReadNil(object target)
    {
      _set(ref BoxedValue.Ref<TTarget>(target), _nil);
    }

    internal override void ReadNil(ref TTarget target)
    {
      _set(ref target, _nil);
    }

    internal override void SetBoxed(object target, object value)
    {
      _set(ref BoxedValue.Ref<TTarget>(target), value is null ? default(TValue) : (TValue)value);
    }
  }

  /// <summary>
  /// Set by reflection (static properties, or when delegates cannot be bound).
  /// </summary>
  internal sealed class BoxedPropReader : PropReader
  {
    private readonly Serializer _serializer;
    private ValueReader _reader;

    public BoxedPropReader(Serializer serializer, FullPropertyInfo info) : base(info)
    {
      _serializer = serializer;
    }

    public override void Read(ReadContext c, object target)
    {
      ValueReader reader = _reader ?? (_reader = _serializer.ReaderFor(Info.DeclaredType, Info));
      Info.SetValue(target, reader.ReadBoxed(c, Info));
    }

    public override void ReadNil(object target)
    {
      Info.SetValue(target, Info.NilValue(_serializer.Options));
    }
  }

  /// <summary>
  /// A member whose value is read into the instance it holds (docs/Populate.md, Core's Population): an object through the reader of the member's type with <see cref="ReadContext.Into"/> set,
  /// a collection read as usual, then copied into the one the member holds (cleared first). When the member holds nothing that can be read into, a settable member gets the value
  /// read (<see cref="_setter"/>), one without a setter skips it. Never by the generated or compiled code (their GeneratedId is -1).
  /// </summary>
  internal sealed class PopulatePropReader : PropReader
  {
    private readonly Serializer _serializer;
    private readonly bool _fill;

    /// <summary>
    /// The reader of a settable member as without populating, null for a member without a setter.
    /// </summary>
    private readonly PropReader _setter;

    private ValueReader _reader;

    internal PopulatePropReader(Serializer serializer, FullPropertyInfo info, MemberPopulation population, PropReader setter) : base(info)
    {
      _serializer = serializer;
      _fill = population == MemberPopulation.Fill;
      _setter = setter;
    }

    public override void Read(ReadContext c, object target)
    {
      object existing = Info.GetValue(target);
      if (existing is null || c.R.Peek() == 0xC0 || !(_fill ? GetOnlyCollection.CanFill(existing) : Population.CanReadInto(existing, _serializer.Options)))
      {
        if (_setter != null)
          _setter.Read(c, target); // a new instance, or nil
        else
          c.R.Skip(c.Depth); // nothing to read into: left as it is
        return;
      }

      ValueReader reader = _reader ?? (_reader = _serializer.ReaderFor(Info.DeclaredType, Info));
      if (_fill)
      {
        object items = reader.ReadBoxed(c, Info);
        if (items != null && !ReferenceEquals(items, existing))
          GetOnlyCollection.Fill(existing, items);
        return;
      }

      object into = c.Into;
      int intoAt = c.IntoAt;
      c.Into = existing;
      c.IntoAt = c.R.Pos;
      object read;
      try
      {
        read = reader.ReadBoxed(c, Info);
      }
      finally
      {
        c.Into = into;
        c.IntoAt = intoAt;
      }
      if (ReferenceEquals(read, existing))
        return;
      if (_setter is null)
        throw ReadDifferences.NotConverted(c.ConversionSettings(), new MsgPackException($"The {Info.Kind} {Info.Member.DeclaringType.Name}.{Info.Name} has no setter, so it keeps its {existing.GetType().Name}: the data has {(read is null ? "nil" : "another object (a reference)")} for it."));
      _setter.SetBoxed(target, read);
    }

    public override void ReadNil(object target)
    {
      _setter?.ReadNil(target); // a member without a setter keeps what it holds
    }

    internal override void SetBoxed(object target, object value)
    {
      if (_setter != null)
        _setter.SetBoxed(target, value);
    }
  }

  /// <summary>
  /// A property without a setter whose value is skipped (FullPropertyInfo.IsComputed, see GetOnlyProperties.Computed).
  /// </summary>
  internal sealed class ComputedPropReader : PropReader
  {
    public ComputedPropReader(FullPropertyInfo info) : base(info)
    {
    }

    public override void Read(ReadContext c, object target)
    {
      c.R.Skip(c.Depth);
    }

    public override void ReadNil(object target)
    {
    }
  }

  /// <summary>
  /// A computed property of a struct (see <see cref="ComputedPropReader"/>), skipped by reference too.
  /// </summary>
  internal sealed class StructComputedPropReader<T> : RefPropReader<T>
  {
    public StructComputedPropReader(FullPropertyInfo info) : base(info)
    {
    }

    public override void Read(ReadContext c, object target)
    {
      c.R.Skip(c.Depth);
    }

    internal override void Read(ReadContext c, ref T target)
    {
      c.R.Skip(c.Depth);
    }

    public override void ReadNil(object target)
    {
    }

    internal override void ReadNil(ref T target)
    {
    }
  }

  /// <summary>
  /// An object created by the constructor that takes its values (<see cref="ObjectConstructor.WithValues"/>, as LsMsgPack.Core's ObjectConstructor.Arguments): the properties are read
  /// by <see cref="ArgumentReader"/>s into <see cref="ConstructorValues"/>. The constructor is called as soon as the values of all parameters whose properties are read are there
  /// (the properties the data has after them are set directly, without boxing), otherwise when the object ends (<see cref="Create"/>): parameters the data does not have get
  /// the value the writer leaves out. Then the properties no parameter takes that were read before are set.
  /// </summary>
  internal sealed class ConstructorPlan
  {
    /// <summary>
    /// A property no parameter takes that was not read: left as the constructor made it.
    /// </summary>
    internal static readonly object NotRead = new object();

    private readonly ObjectConstructor _constructor;

    internal ObjectConstructor Constructor { get { return _constructor; } }

    /// <summary>
    /// The values before any is read: a parameter whose property is read gets the value the writer leaves out (FullPropertyInfo.NilValue, as a nil sets it), the others their default value
    /// (see ObjectConstructor.Arguments.Create); the other properties <see cref="NotRead"/>.
    /// </summary>
    private readonly object[] _initial;

    /// <summary>
    /// The setters of the properties no parameter takes, by their position in the values after the parameters.
    /// </summary>
    private readonly PropReader[] _setters;

    /// <summary>
    /// A bit per parameter whose property is read (see <see cref="ArgumentReader.Bit"/>): the constructor is called when they are all cleared.
    /// </summary>
    private readonly ulong _awaited;

    /// <param name="props">Gets the reader of each property</param>
    internal ConstructorPlan(Serializer serializer, ObjectConstructor constructor, FullPropertyInfo[] infos, PropReader[] props)
    {
      _constructor = constructor;
      int parameters = constructor.ParameterCount;
      List<object> initial = new List<object>(parameters + infos.Length);
      for (int t = 0; t < parameters; t++)
        initial.Add(constructor.DefaultOf(t));
      List<PropReader> setters = new List<PropReader>();
      for (int t = 0; t < infos.Length; t++)
      {
        FullPropertyInfo info = infos[t];
        if (info.IsComputed) // written only
        {
          props[t] = new ComputedPropReader(info);
          continue;
        }
        object nil = info.NilValue(serializer.Options);
        if (constructor.TryGetParameter(info.Name, out int index))
        {
          initial[index] = nil;
          ArgumentReader parameter = new ArgumentReader(serializer, this, info, index, nil, null);
          _awaited |= parameter.Bit;
          props[t] = parameter;
        }
        else
        {
          PropReader setter = PropReader.Create(serializer, info);
          props[t] = new ArgumentReader(serializer, this, info, initial.Count, nil, setter);
          initial.Add(NotRead);
          setters.Add(setter);
        }
      }
      _initial = initial.ToArray();
      _setters = setters.ToArray();
    }

    /// <summary>
    /// The value of the parameter at <paramref name="index"/> before its property is read (the value a nil sets, or the parameter's default).
    /// </summary>
    internal object InitialOf(int index)
    {
      return _initial[index];
    }

    /// <summary>
    /// What the values of an object are read into: its array is made when the first value is put there (<see cref="ValuesOf"/>), the compiled reader keeps the parameters in locals
    /// (CompiledReader.CreateWithValues).
    /// </summary>
    internal object Collect()
    {
      return new ConstructorValues(_awaited);
    }

    /// <summary>
    /// <see cref="Collect()"/> into the context's values of the object's depth (<see cref="ReadContext.ValuesAtDepth"/>): an object is finished (<see cref="ReadPlan.Finish"/>) before another one
    /// starts at its depth, so they are reused. What a failed object left there (an exception, a restart) is cleared here.
    /// </summary>
    internal ConstructorValues Collect(ReadContext c)
    {
      ConstructorValues[] slots = c.ValuesAtDepth;
      int depth = c.Depth;
      ConstructorValues values;
      if (slots is null || depth >= slots.Length || (values = slots[depth]) is null)
        return NewSlot(c, depth);
      values.Awaited = _awaited;
      values.Values = null;
      values.Created = null;
      return values;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private ConstructorValues NewSlot(ReadContext c, int depth)
    {
      ConstructorValues[] slots = c.ValuesAtDepth;
      if (slots is null || depth >= slots.Length)
      {
        ConstructorValues[] grown = new ConstructorValues[Math.Max(depth + 1, slots is null ? 8 : slots.Length * 2)];
        if (slots != null)
          Array.Copy(slots, grown, slots.Length);
        c.ValuesAtDepth = slots = grown;
      }
      return slots[depth] = new ConstructorValues(_awaited);
    }

    /// <returns>The array of the collected values, made with the initial values when it is not there yet</returns>
    /// <remarks>Not inlined: the compiled reader calls it where it hands an object over, which made its code too large for the JIT to inline the value reads (TryReadString).</remarks>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal object[] ValuesOf(ConstructorValues collected)
    {
      object[] values = collected.Values;
      if (values is null)
      {
        values = new object[_initial.Length];
        Array.Copy(_initial, values, values.Length); // a third of Clone's time (52 ns for 5 values on .NET 8)
        collected.Values = values;
      }
      return values;
    }

    /// <summary>
    /// The compiled reader put the values of the parameters in <paramref name="seen"/> into the values (<see cref="ValuesOf"/>) before the runtime's loop goes on: the constructor is called
    /// when they were the last ones awaited, as <see cref="ArgumentReader"/> calls it when it receives the last one.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)] // see ValuesOf
    internal void Received(ConstructorValues collected, ulong seen)
    {
      if (seen != 0 && (collected.Awaited &= ~seen) == 0)
        Construct(collected);
    }

    /// <summary>
    /// The object, once its values are read: created now when the values of some parameters were not there.
    /// </summary>
    /// <param name="collected">From <see cref="Collect"/>, with the values read</param>

    /// <summary>
    /// Calls the constructor (an exception of it is passed on as it is), then sets the other properties that were read.
    /// </summary>
    internal object Construct(ConstructorValues collected)
    {
      return Constructed(collected, _constructor.Invoke(ValuesOf(collected)));
    }

    /// <summary>
    /// The object is created (by <see cref="Construct"/> or the compiled reader's constructor call): OnDeserializing, then the other properties that were read are set.
    /// </summary>
    internal object Constructed(ConstructorValues collected, object result)
    {
      _constructor.Callbacks?.OnDeserializing(result); // after the constructor, before the other properties (as Core's ObjectConstructor.Arguments)
      object[] values = collected.Values;
      if (values != null) // null: nothing was put there (the compiled reader keeps the parameters in locals, no other property was read)
      {
        int parameters = values.Length - _setters.Length;
        for (int t = parameters; t < values.Length; t++)
          if (!ReferenceEquals(values[t], NotRead))
            _setters[t - parameters].SetBoxed(result, values[t]);
      }
      collected.Created = result;
      return result;
    }
  }

  /// <summary>
  /// The values of an object read for its constructor (see <see cref="ConstructorPlan"/>), and the object once it is created.
  /// </summary>
  internal sealed class ConstructorValues
  {
    /// <summary>
    /// The parameters, then the properties no parameter takes (<see cref="ConstructorPlan.NotRead"/> until read); null until a value is put there (<see cref="ConstructorPlan.ValuesOf"/>).
    /// </summary>
    internal object[] Values;

    /// <summary>
    /// The bits of the parameters whose values are still to be read.
    /// </summary>
    internal ulong Awaited;

    /// <summary>
    /// The object, null until the constructor is called.
    /// </summary>
    internal object Created;

    internal ConstructorValues(ulong awaited)
    {
      Awaited = awaited;
    }
  }

  /// <summary>
  /// Reads the value of a property for an object created by its constructor (see <see cref="ConstructorPlan"/>): into the collected values, or, for a property no parameter takes,
  /// into the object once it is created.
  /// </summary>
  internal sealed class ArgumentReader : PropReader
  {
    private readonly Serializer _serializer;
    private readonly ConstructorPlan _plan;
    private readonly int _index;
    private readonly object _nil;

    /// <summary>
    /// The reader setting the property, null for a parameter.
    /// </summary>
    private readonly PropReader _setter;

    /// <summary>
    /// The bit of a parameter in <see cref="ConstructorValues.Awaited"/>: parameters after the 63rd share the last one, which is never cleared (the constructor is called at the end).
    /// </summary>
    internal readonly ulong Bit;

    private ValueReader _reader;

    /// <summary>
    /// The position of the value in the collected values (for a parameter: the parameter's position).
    /// </summary>
    internal int Index { get { return _index; } }

    /// <summary>
    /// The value of a nil (FullPropertyInfo.NilValue).
    /// </summary>
    internal object Nil { get { return _nil; } }

    /// <summary>
    /// A parameter of the constructor takes the value (otherwise a property no parameter takes, set after the constructor).
    /// </summary>
    internal bool IsParameter { get { return _setter is null; } }

    /// <summary>
    /// The reader of the value's type (the compiled reader calls it typed).
    /// </summary>
    internal ValueReader Reader()
    {
      return _reader ?? (_reader = _serializer.ReaderFor(Info.DeclaredType, Info));
    }

    /// <param name="index">The position of the value in the collected values</param>
    /// <param name="nil">The value of a nil (FullPropertyInfo.NilValue)</param>
    /// <param name="setter">The reader setting the property when no parameter takes it, otherwise null</param>
    internal ArgumentReader(Serializer serializer, ConstructorPlan plan, FullPropertyInfo info, int index, object nil, PropReader setter) : base(info)
    {
      _serializer = serializer;
      _plan = plan;
      _index = index;
      _nil = nil;
      _setter = setter;
      if (setter is null)
        Bit = 1UL << Math.Min(index, 63);
    }

    public override void Read(ReadContext c, object target)
    {
      ConstructorValues values = (ConstructorValues)target;
      if (values.Created != null)
      {
        if (_setter is null)
          c.R.Skip(c.Depth); // a parameter again (a duplicate key): the first value is kept
        else
          _setter.Read(c, values.Created);
        return;
      }
      ValueReader reader = _reader ?? (_reader = _serializer.ReaderFor(Info.DeclaredType, Info));
      object value = reader.ReadBoxed(c, Info);
      _plan.ValuesOf(values)[_index] = value;
      Received(values);
    }

    public override void ReadNil(object target)
    {
      ConstructorValues values = (ConstructorValues)target;
      if (values.Created != null)
      {
        _setter?.ReadNil(values.Created);
        return;
      }
      _plan.ValuesOf(values)[_index] = _nil;
      Received(values);
    }

    private void Received(ConstructorValues values)
    {
      if (_setter is null && Bit != 1UL << 63 && (values.Awaited &= ~Bit) == 0)
        _plan.Construct(values); // the properties after it are set directly
    }
  }

  /// <summary>
  /// The indexed schema of the data, bound to the local types: the types by id, and per type the properties by the index of their name.
  /// </summary>
  internal sealed class BoundSchema
  {
    private readonly IndexedSchemaTypeResolver _schema;
    /// <summary>
    /// The binding of each plan read with this schema (<see cref="Cached.Props"/> null: the type is not in the schema), behind <see cref="ReadPlan.LastBinding"/>: a class below several root types
    /// finds its binding to the schema of each by one lookup, without allocating.
    /// </summary>
    private readonly ConcurrentDictionary<ReadPlan, Cached> _bindings = new ConcurrentDictionary<ReadPlan, Cached>();

    /// <summary>
    /// Used by many calls (a frozen session), the plans remember their binding to it.
    /// </summary>
    private readonly bool _shared;

    internal bool Shared { get { return _shared; } }

    internal BoundSchema(IndexedSchemaTypeResolver schema, bool shared)
    {
      _schema = schema;
      _shared = shared;
    }

    /// <returns>The name of the property with this index in the schema entry of the type, otherwise the index</returns>
    internal object NameOf(ReadPlan plan, long index)
    {
      if (_schema.ByType.TryGetValue(plan.Type, out ComplexTypeDef def) && index >= 0 && index < def.Props.Count && def.Props[(int)index] != null)
        return def.Props[(int)index];
      return index;
    }

    /// <returns>null when the id is not in the schema or its type is unknown</returns>
    internal Type TypeById(long id)
    {
      if (id < 0 || id >= _schema.ByTypeId.Count)
        return null;
      return _schema.ByTypeId[(int)id].Type;
    }

    internal sealed class Cached
    {
      internal readonly BoundSchema Schema;
      internal readonly PropReader[] Props;

      internal Cached(BoundSchema schema, PropReader[] props)
      {
        Schema = schema;
        Props = props;
      }
    }

    /// <returns>null when the type is not in the schema (LsMsgPack would add it, which is left to it)</returns>
    internal PropReader[] Binding(ReadPlan plan)
    {
      Cached last = plan.LastBinding;
      if (last != null && ReferenceEquals(last.Schema, this))
        return last.Props;
      return BindingOfAnother(plan, last);
    }

    private PropReader[] BindingOfAnother(ReadPlan plan, Cached last)
    {
      Cached previous = plan.PreviousBinding;
      Cached cached = previous != null && ReferenceEquals(previous.Schema, this) ? previous : Bind(plan);
      if (_shared)
      {
        plan.PreviousBinding = last; // each is checked before it is used: another thread may swap them at the same time
        plan.LastBinding = cached;
      }
      return cached.Props;
    }

    private Cached Bind(ReadPlan plan)
    {
      if (_bindings.TryGetValue(plan, out Cached cached))
        return cached;

      PropReader[] bound = null;
      if (_schema.TryGetDef(plan.Type, out ComplexTypeDef def) && !def.IsCollection)
      {
        bound = new PropReader[def.Props.Count];
        for (int t = 0; t < bound.Length; t++)
          bound[t] = def.Props[t] is null ? null : plan.FindByName(def.Props[t]);
        if (plan.OtherNames)
          BindDotNetNames(bound, plan, def);
        if (plan.CaseInsensitive)
          BindIgnoringCase(bound, plan, def);
      }
      return _bindings.GetOrAdd(plan, new Cached(this, bound)); // another thread's binding is the same
    }

    /// <summary>
    /// <see cref="MsgPackOptions.PropertyNamingPolicy"/>: the properties the entry names by their .NET names (a writer without the policy), where the written name is not in it.
    /// </summary>
    private static void BindDotNetNames(PropReader[] bound, ReadPlan plan, ComplexTypeDef def)
    {
      for (int t = 0; t < bound.Length; t++)
      {
        if (bound[t] != null || def.Props[t] is null)
          continue;
        PropReader prop = plan.FindByDotNetName(def.Props[t]);
        if (prop != null && Array.IndexOf(bound, prop) < 0)
          bound[t] = prop;
      }
    }

    /// <summary>
    /// <see cref="MsgPackOptions.PropertyNameCaseInsensitive"/>: the properties the entry names only ignoring case (see <see cref="ComplexTypeDef.IdsIgnoringCase"/>).
    /// </summary>
    private static void BindIgnoringCase(PropReader[] bound, ReadPlan plan, ComplexTypeDef def)
    {
      string[] names = new string[plan.Props.Length];
      for (int t = 0; t < names.Length; t++)
        names[t] = plan.Props[t].Name;
      Dictionary<string, int> ids = def.IdsIgnoringCase(names);
      if (ids.Count == 0)
        return;
      for (int t = 0; t < names.Length; t++)
        if (ids.TryGetValue(names[t], out int position) && bound[position] is null)
          bound[position] = plan.Props[t];
    }
  }
}
