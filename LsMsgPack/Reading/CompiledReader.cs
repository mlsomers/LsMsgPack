using LsMsgPack;
using LsMsgPack.Meta;
using LsMsgPack.Generated;
using LsMsgPack.IO;
using LsMsgPack.Writing;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;

namespace LsMsgPack.Reading
{
  internal delegate void CompiledReadPositional<T>(ReadContext c, T o, PropReader[] props, int items, GeneratedReadPlan p);

  internal delegate bool CompiledReadMap<T>(ReadContext c, T o, ReadPlan plan, PropReader[] bound, int count, GeneratedReadPlan p);

  internal delegate void CompiledRefReadPositional<T>(ReadContext c, ref T o, PropReader[] props, int items, GeneratedReadPlan p);

  internal delegate bool CompiledRefReadMap<T>(ReadContext c, ref T o, ReadPlan plan, PropReader[] bound, int count, GeneratedReadPlan p);

  /// <param name="finish">The array ends after <paramref name="items"/>: the object is created, otherwise the values go to <paramref name="o"/> for the runtime's loop</param>
  internal delegate void CompiledReadArguments(ReadContext c, ConstructorValues o, PropReader[] props, int items, bool finish, GeneratedReadPlan p);

  /// <summary>
  /// The reader of one <see cref="ReadPlan"/> compiled at runtime (see <see cref="CompiledReader"/>).
  /// </summary>
  internal interface ICompiledReader
  {
    /// <summary>
    /// Compiles the reader of a layout (throws when it cannot).
    /// </summary>
    /// <param name="map">The map layout, otherwise arrays</param>
    void Compile(bool map);

    /// <summary>
    /// Compiles the loop over the keys of maps with the indexed schema (<see cref="CompiledReads.Indexed"/>): the objects <see cref="CompiledReads.InOrder"/> refuses.
    /// </summary>
    void CompileLoop();

    /// <summary>
    /// Whether the reader of the layout is compiled (the tests ask).
    /// </summary>
    bool IsCompiled(bool map);
  }

  /// <summary>
  /// What the compiled readers of a class and of a struct share: the plan and its members, the reader of a layout the plan did not compile yet, and which arrays of properties are in the plan's order.
  /// </summary>
  internal sealed class CompiledReads
  {
    internal readonly Type Type;
    internal readonly CompiledReader.Member[] Members;
    internal readonly Serializer Serializer;

    /// <summary>
    /// The keys the reader of maps compares as constants: each property's name with the header of a string, as the writers write it, or with the indexed schema (<see cref="Indexed"/>) its position
    /// as these options write it. Null when only <see cref="Limit"/> is used.
    /// </summary>
    internal readonly byte[][] Keys;

    /// <summary>
    /// Maps with the indexed schema: the keys are the positions of the properties, read straight-line when the schema lists them in the plan's order (<see cref="InOrder"/>), otherwise by a loop.
    /// </summary>
    internal readonly bool Indexed;
    private readonly PropReader[] _props;
    private readonly bool _atOnce;
    private ICompiledReader _owner;
    private int _positionalAsked;
    private int _mapAsked;
    private int _loopAsked;

    /// <summary>
    /// The array of properties checked last (the plan's own, or its binding to the schema read last) and how many of its positions are the plan's properties in the plan's order.
    /// </summary>
    private Order _last;

    private sealed class Order
    {
      internal readonly PropReader[] Props;
      internal readonly int Limit;

      internal Order(PropReader[] props, int limit)
      {
        Props = props;
        Limit = limit;
      }
    }

    /// <param name="atOnce">A layout is compiled when its first object is read, on the calling thread (<see cref="LsMsgPackOptions.CompileReadersAfter"/> 0), otherwise on the thread pool</param>
    /// <param name="members">Null when only <see cref="Limit"/> is used</param>
    /// <param name="names">Maps are keyed by names (also with <see cref="MsgPackOptions.PropertyNameCaseInsensitive"/>: the keys that are the names are read straight-line, the runtime's loop matches the others)</param>
    internal CompiledReads(Serializer serializer, Type type, CompiledReader.Member[] members, PropReader[] props, bool atOnce, bool names)
    {
      Serializer = serializer;
      Type = type;
      Members = members;
      if (names)
      {
        Keys = new byte[props.Length][];
        for (int t = 0; t < props.Length; t++)
          Keys[t] = CompiledReader.Key(props[t].NameBytes);
      }
      else if (members != null)
      {
        Indexed = true;
        Keys = CompiledReader.IndexKeys(serializer, props.Length);
      }
      _props = props;
      _atOnce = atOnce;
      _last = new Order(props, props.Length);
    }

    internal void SetOwner(ICompiledReader owner)
    {
      _owner = owner;
    }

    /// <summary>
    /// The compiled code of an array reads the values by position, straight-line: position t is the plan's property t. So it reads the positions of <paramref name="props"/> (the plan's properties,
    /// or their binding to a schema, which is in the order of the writer's class) up to the first one that is another property, or none (a class with other properties).
    /// </summary>
    /// <returns>The number of positions the compiled code reads; the runtime's loop reads the ones after them</returns>
    /// <param name="c">Its <see cref="ReadContext.Bound"/> says whether <paramref name="props"/> is the binding to a shared schema (kept), or to the schema of one call (a new array per call)</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal int Limit(PropReader[] props, ReadContext c)
    {
      Order last = _last;
      return ReferenceEquals(last.Props, props) ? last.Limit : Check(props, c);
    }

    /// <summary>
    /// <see cref="Indexed"/>: whether the entries of a map can be read straight-line: the schema's entry of the type starts with all of the plan's properties, in the plan's order.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool InOrder(PropReader[] bound, int count, ReadContext c)
    {
      return count == 0 || (c.Schema && Limit(bound, c) == _props.Length); // without entries nothing is bound
    }

    /// <summary>
    /// The arrays checked before <see cref="_last"/> (the bindings to shared schemas), made when a second one shows up (a class below several root types is bound to the schema of each, any number of them).
    /// Weak, so the bindings to the schemas a grown one replaced can go; a lookup takes no lock and allocates nothing.
    /// </summary>
    private ConditionalWeakTable<PropReader[], Order> _orders;

    /// <summary>
    /// The array <see cref="_last"/> replaced (a binding to a shared schema): two root types read in turn with this class below both swap them, more go to <see cref="_orders"/>.
    /// </summary>
    private Order _previous;

    /// <returns><paramref name="order"/>, or the one another thread kept for the same array first</returns>
    private Order Keep(Order previous, Order order)
    {
      ConditionalWeakTable<PropReader[], Order> orders = Volatile.Read(ref _orders);
      if (orders is null)
      {
        ConditionalWeakTable<PropReader[], Order> made = new ConditionalWeakTable<PropReader[], Order>();
        orders = Interlocked.CompareExchange(ref _orders, made, null) ?? made;
      }
      orders.GetValue(previous.Props, p => previous); // (in a method of its own: the closure is made where the method starts)
      return orders.GetValue(order.Props, p => order);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private int Check(PropReader[] props, ReadContext c)
    {
      Order previous = _previous;
      if (previous != null && ReferenceEquals(previous.Props, props))
      {
        _previous = _last; // each is checked before it is used: another thread may swap them at the same time
        _last = previous;
        return previous.Limit;
      }
      ConditionalWeakTable<PropReader[], Order> orders = Volatile.Read(ref _orders);
      if (orders != null && orders.TryGetValue(props, out Order known))
      {
        _previous = _last;
        _last = known;
        return known.Limit;
      }

      PropReader[] own = _props;
      int limit = 0;
      while (limit < own.Length && limit < props.Length && ReferenceEquals(props[limit], own[limit]))
        limit++;
      Order order = new Order(props, limit); // one store: other threads read the pair
      BoundSchema bound = c.Bound;
      if (bound is null || bound.Shared) // the arrays of a schema of one call are not seen again
      {
        order = Keep(_last, order);
        _previous = _last;
      }
      _last = order;
      return limit;
    }

    /// <summary>
    /// A layout the plan did not compile (data in the other layout than the options write) is read by the runtime's loop until its reader is compiled: once, a failure keeps the runtime's loop.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal void Ask(bool map)
    {
      if (Interlocked.Exchange(ref map ? ref _mapAsked : ref _positionalAsked, 1) != 0)
        return;
      if (_atOnce)
        TryCompile(map);
      else
        ThreadPool.UnsafeQueueUserWorkItem(state => ((CompiledReads)state).TryCompile(map), this); // no ExecutionContext: nothing of the caller's is needed or kept
    }

    /// <summary>
    /// The loop of maps with the indexed schema is compiled when the first object needs it (as <see cref="Ask"/>).
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal void AskLoop()
    {
      if (Interlocked.Exchange(ref _loopAsked, 1) != 0)
        return;
      if (_atOnce)
        TryCompileLoop();
      else
        ThreadPool.UnsafeQueueUserWorkItem(state => ((CompiledReads)state).TryCompileLoop(), this);
    }

    private void TryCompileLoop()
    {
      try
      {
        _owner.CompileLoop();
      }
      catch (Exception) // as TryCompile
      {
      }
    }

    private void TryCompile(bool map)
    {
      try
      {
        _owner.Compile(map);
      }
      catch (Exception) // a type or runtime the expressions do not handle: the runtime's loop reads it, as before
      {
      }
    }

    /// <summary>
    /// The layout is compiled by the plan (not asked for again).
    /// </summary>
    internal void Compiled(bool map)
    {
      if (map)
        _mapAsked = 1;
      else
        _positionalAsked = 1;
    }
  }

  /// <summary>
  /// The reader of a class compiled at runtime: what the source generator writes as <see cref="GeneratedObjectCode{T}.ReadPositional"/> and <see cref="GeneratedObjectCode{T}.ReadMap"/>.
  /// Derived from <see cref="GeneratedObjectCode"/> itself: one virtual call and the delegate per object.
  /// </summary>
  internal sealed class CompiledObjectReader<T> : GeneratedObjectCode, ICompiledReader where T : class
  {
    private readonly CompiledReads _reads;
    private CompiledReadPositional<T> _positional;
    private CompiledReadMap<T> _map;
    private CompiledReadMap<T> _loop; // CompiledReads.Indexed

    public CompiledObjectReader(CompiledReads reads) : base(null, null, GeneratedCapabilities.ReadPositional | GeneratedCapabilities.ReadPositionalNil | GeneratedCapabilities.ReadMap | GeneratedCapabilities.ReadFormats)
    {
      _reads = reads;
      reads.SetOwner(this);
    }

    public void Compile(bool map)
    {
      if (map)
        _map = CompiledReader.InSequence<CompiledReadMap<T>>(_reads, false);
      else
        _positional = CompiledReader.Positional<CompiledReadPositional<T>>(_reads.Serializer, _reads.Type, false, _reads.Members);
      _reads.Compiled(map);
    }

    public void CompileLoop()
    {
      _loop = CompiledReader.Map<CompiledReadMap<T>>(_reads.Type, false, _reads.Members);
    }

    public bool IsCompiled(bool map)
    {
      return map ? _map != null : _positional != null;
    }

    internal override void ReadPositionalBoxed(ReadContext c, object target, PropReader[] props, int items, GeneratedReadPlan p)
    {
      CompiledReadPositional<T> positional = _positional;
      int direct = 0;
      if (positional is null)
        _reads.Ask(false);
      else
      {
        int limit = _reads.Limit(props, c);
        direct = items < limit ? items : limit;
        positional(c, Unsafe.As<T>(target), props, direct, p); // an instance of the plan's type
      }
      if (direct < items)
        CompiledReader.Rest(c, target, props, direct, items);
    }

    internal override bool ReadMapBoxed(ReadContext c, object target, ReadPlan plan, PropReader[] bound, int count, GeneratedReadPlan p)
    {
      CompiledReadMap<T> map = _map;
      if (_reads.Indexed && !_reads.InOrder(bound, count, c))
      {
        map = _loop;
        if (map is null)
          _reads.AskLoop();
      }
      else if (map is null)
        _reads.Ask(true);
      if (map is null)
      {
        return CompiledReader.Entries(c, target, plan, bound, count);
      }
      return map(c, Unsafe.As<T>(target), plan, bound, count, p);
    }

    internal override bool ReadValueBoxed(ReadContext c, object target, int id, GeneratedReadPlan p)
    {
      return false; // the loops are compiled, not a call per value
    }

    internal override int WriteBoxed(WriteContext c, object value, byte[][] keys, FullPropertyInfo[] infos, GeneratedWritePlan p, out int end)
    {
      throw new NotSupportedException();
    }

    internal override void WriteUnrolledBoxed(WriteContext c, object value, FullPropertyInfo[] infos, GeneratedWritePlan p)
    {
      throw new NotSupportedException();
    }
  }

  /// <summary>
  /// <see cref="CompiledObjectReader{T}"/> for a struct by reference (<see cref="GeneratedStructCode{T}"/>: ObjectReader.ReadByRef and ReadPositionalByRef call it, a struct in a box through its Unboxer).
  /// </summary>
  internal sealed class CompiledStructReader<T> : GeneratedStructCode<T>, ICompiledReader where T : struct
  {
    private readonly CompiledReads _reads;
    private CompiledRefReadPositional<T> _positional;
    private CompiledRefReadMap<T> _map;
    private CompiledRefReadMap<T> _loop; // CompiledReads.Indexed

    public CompiledStructReader(CompiledReads reads) : base(null, null, GeneratedCapabilities.ReadPositional | GeneratedCapabilities.ReadPositionalNil | GeneratedCapabilities.ReadMap | GeneratedCapabilities.ReadFormats)
    {
      _reads = reads;
      reads.SetOwner(this);
      Unboxer = new StructUnboxer<T, T>(); // what GeneratedValues.Struct gives the generated code: a struct read into a box
    }

    public void Compile(bool map)
    {
      if (map)
        _map = CompiledReader.InSequence<CompiledRefReadMap<T>>(_reads, true);
      else
        _positional = CompiledReader.Positional<CompiledRefReadPositional<T>>(_reads.Serializer, _reads.Type, true, _reads.Members);
      _reads.Compiled(map);
    }

    public void CompileLoop()
    {
      _loop = CompiledReader.Map<CompiledRefReadMap<T>>(_reads.Type, true, _reads.Members);
    }

    public bool IsCompiled(bool map)
    {
      return map ? _map != null : _positional != null;
    }

    public override void ReadPositional(ReadContext c, ref T target, PropReader[] props, int items, GeneratedReadPlan p)
    {
      CompiledRefReadPositional<T> positional = _positional;
      int direct = 0;
      if (positional is null)
        _reads.Ask(false);
      else
      {
        int limit = _reads.Limit(props, c);
        direct = items < limit ? items : limit;
        positional(c, ref target, props, direct, p);
      }
      if (direct < items)
        CompiledReader.Rest(c, ref target, props, direct, items);
    }

    public override bool ReadMap(ReadContext c, ref T target, ReadPlan plan, PropReader[] bound, int count, GeneratedReadPlan p)
    {
      CompiledRefReadMap<T> map = _map;
      if (_reads.Indexed && !_reads.InOrder(bound, count, c))
      {
        map = _loop;
        if (map is null)
          _reads.AskLoop();
      }
      else if (map is null)
        _reads.Ask(true);
      if (map is null)
      {
        return CompiledReader.Entries(c, ref target, plan, bound, count);
      }
      return map(c, ref target, plan, bound, count, p);
    }
  }

  /// <summary>
  /// The reader of a type created by the constructor that takes its values (<see cref="ReadPlan.WithValues"/>: C# positional records, F# records and union cases), compiled at runtime
  /// (<see cref="CompiledReader.CreateWithValues"/>). The target is the plan's <see cref="ConstructorValues"/>: the values of the parameters are read into typed locals and the constructor
  /// is called by the compiled code, so nothing is boxed and no array is made for them; the runtime's loop (<see cref="ArgumentReader"/>s) gets them when this code hands an object over.
  /// </summary>
  internal sealed class CompiledValuesReader : GeneratedObjectCode, ICompiledReader
  {
    private readonly CompiledReads _reads;
    private readonly ConstructorPlan _plan;
    private CompiledReadArguments _positional;
    private CompiledReadMap<ConstructorValues> _map;
    private CompiledReadMap<ConstructorValues> _loop; // CompiledReads.Indexed

    public CompiledValuesReader(CompiledReads reads, ConstructorPlan plan) : base(null, null, GeneratedCapabilities.ReadPositional | GeneratedCapabilities.ReadPositionalNil | GeneratedCapabilities.ReadMap | GeneratedCapabilities.ReadFormats)
    {
      _reads = reads;
      _plan = plan;
      reads.SetOwner(this);
    }

    public void Compile(bool map)
    {
      if (map)
        _map = CompiledReader.InSequence<CompiledReadMap<ConstructorValues>>(_reads, false, _plan);
      else
        _positional = CompiledReader.Positional<CompiledReadArguments>(_reads.Serializer, _reads.Type, false, _reads.Members, _plan);
      _reads.Compiled(map);
    }

    public void CompileLoop()
    {
      _loop = CompiledReader.Map<CompiledReadMap<ConstructorValues>>(_reads.Type, false, _reads.Members, _plan);
    }

    public bool IsCompiled(bool map)
    {
      return map ? _map != null : _positional != null;
    }

    internal override void ReadPositionalBoxed(ReadContext c, object target, PropReader[] props, int items, GeneratedReadPlan p)
    {
      CompiledReadArguments positional = _positional;
      int direct = 0;
      if (positional is null)
        _reads.Ask(false);
      else
      {
        int limit = _reads.Limit(props, c);
        direct = items < limit ? items : limit;
        positional(c, Unsafe.As<ConstructorValues>(target), props, direct, direct == items, p); // the plan's ConstructorPlan.Collect
      }
      if (direct < items)
        CompiledReader.Rest(c, target, props, direct, items);
    }

    internal override bool ReadMapBoxed(ReadContext c, object target, ReadPlan plan, PropReader[] bound, int count, GeneratedReadPlan p)
    {
      CompiledReadMap<ConstructorValues> map = _map;
      if (_reads.Indexed && !_reads.InOrder(bound, count, c))
      {
        map = _loop;
        if (map is null)
          _reads.AskLoop();
      }
      else if (map is null)
        _reads.Ask(true);
      if (map is null)
      {
        return CompiledReader.Entries(c, target, plan, bound, count);
      }
      return map(c, Unsafe.As<ConstructorValues>(target), plan, bound, count, p);
    }

    internal override bool ReadValueBoxed(ReadContext c, object target, int id, GeneratedReadPlan p)
    {
      return false;
    }

    internal override int WriteBoxed(WriteContext c, object value, byte[][] keys, FullPropertyInfo[] infos, GeneratedWritePlan p, out int end)
    {
      throw new NotSupportedException();
    }

    internal override void WriteUnrolledBoxed(WriteContext c, object value, FullPropertyInfo[] infos, GeneratedWritePlan p)
    {
      throw new NotSupportedException();
    }
  }

  /// <summary>
  /// Readers compiled per <see cref="ReadPlan"/> at runtime (<see cref="LsMsgPackOptions.CompileReadersAfter"/>): the code of the source generator's readers as expression trees, so the per property
  /// costs of the runtime's plans go for the values of simple types (a virtual call and a setter delegate per property: <see cref="PropReader{TTarget, TValue}"/>). The counterpart of the compiled writers (CompiledWriter).
  /// <para>Per plan. Arrays are read straight-line: position t is the plan's property t (see <see cref="CompiledReads.Limit"/>). Maps with the indexed schema too when it has the properties in the plan's
  /// order, otherwise by a loop over the keys with a switch over the plan's properties (<see cref="PropReader.CompiledId"/>). Maps keyed by names straight-line, each key compared with the next property's name as constants
  /// (<see cref="InSequence{TDelegate}"/>; also with PropertyNameCaseInsensitive: a key that is a property's name sets that property in the runtime's loop too, the first other key goes to it with its rules).
  /// Invoices, A/B on .NET 8: arrays 5.7 -> 4.4 ms,
  /// maps with the schema 5.7 -> 5.3 ms, with names 6.8-6.9 -> 4.7 ms (a loop over the keys with the names compared inline: 6.7 ms; a call per key: 7.9 ms).</para>
  /// <para>A value is read here when it is in the format the reader of its type reads directly (the same calls as that reader makes), otherwise the property's reader reads it from where it starts:
  /// the same values, conversions and errors. Properties of other types (objects, collections...) and the ones without a setter this code can call are read by their readers.</para>
  /// <para>The straight-line readers have the position in a local (<see cref="MsgPackReadRun"/>), and read small objects of only numbers within the object that has them (<see cref="Nested"/>).</para>
  /// </summary>
  internal static class CompiledReader
  {
    private const string Reason = "Only where the runtime compiles dynamic code (CompiledWriter.Supported): the expressions reference the plan's properties (kept as the model types are) and LsMsgPack's own members.";

    /// <summary>
    /// A property of the plan (by its position).
    /// </summary>
    internal sealed class Member
    {
      /// <summary>
      /// The property or field.
      /// </summary>
      internal readonly MemberInfo Info;

      /// <summary>
      /// How this code reads the value (of the underlying type of a nullable), None when the property's reader reads it.
      /// </summary>
      internal readonly GeneratedKind Kind;
      internal readonly Type Type;

      /// <summary>
      /// A [DefaultValue]: what a nil of the array layout sets is the reader's to decide (PropReader.ReadNil).
      /// </summary>
      internal readonly bool HasDefaultValue;

      internal Member(MemberInfo info, Type type, GeneratedKind kind, bool hasDefaultValue)
      {
        Info = info;
        Type = type;
        Kind = kind;
        HasDefaultValue = hasDefaultValue;
      }

      /// <summary>
      /// A constructor with values (<see cref="CreateWithValues"/>): the local holding the value of the parameter that takes this property, null for a property set after the constructor
      /// (read by its <see cref="ArgumentReader"/> into the collected values).
      /// </summary>
      internal ParameterExpression Argument;

      /// <summary>
      /// The position of that parameter.
      /// </summary>
      internal int ArgumentIndex;

      /// <summary>
      /// A constructor with values: the local holding the value of a property no parameter takes, set after the constructor when its <see cref="Bit"/> is seen (a class; null for the
      /// properties their ArgumentReader reads, and for parameters).
      /// </summary>
      internal ParameterExpression After;

      /// <summary>
      /// The position of the value of <see cref="After"/> in the collected values (<see cref="ArgumentReader.Index"/>).
      /// </summary>
      internal int AfterIndex;

      /// <summary>
      /// The parameter's bit in <see cref="ConstructorValues.Awaited"/> (<see cref="ArgumentReader.Bit"/>).
      /// </summary>
      internal ulong Bit;

      /// <summary>
      /// The reader of the parameter's type (a <see cref="ValueReader{T}"/>, <see cref="ArgumentReader.Reader"/>): a value this code does not read itself.
      /// </summary>
      internal ValueReader Reader;

      /// <summary>
      /// The property, passed to <see cref="Reader"/> as ArgumentReader does.
      /// </summary>
      internal FullPropertyInfo Property;

      /// <summary>
      /// The value a nil of the array layout sets (<see cref="ArgumentReader.Nil"/>).
      /// </summary>
      internal object Nil;

      /// <summary>
      /// A small object of only numbers, read within the code of the object that has it (<see cref="NestedOf"/>); null for the others (<see cref="Kind"/> is None either way).
      /// </summary>
      internal Nested Nested;
    }

    #region Objects of numbers within the object

    /// <summary>
    /// A struct or class of only numbers (and structs of those: a vector, a color, a box) that is read as part of the object that has it, without the calls to its property reader, reader, plan and code.
    /// Whole or not at all: its values are read into locals, the object is made and set when all of them were in the formats the writers write, anything else (another number of items, a type id,
    /// a nil, another key...) leaves it to the property's reader, from where the value starts.
    /// </summary>
    internal sealed class Nested
    {
      internal Type Type;
      internal Member[] Members;
      internal byte[][] Keys; // of maps: the names, or the positions with the indexed schema
      internal ConstructorInfo Constructor; // null for a struct (its default)
      internal NestedBinding Binding; // null without the indexed schema

      /// <summary>
      /// The levels of objects, 1 without objects within it.
      /// </summary>
      internal int Levels = 1;
    }

    /// <summary>
    /// The indexed schema: whether the items of an array of the type are its properties in the order the compiled code reads them (as <see cref="CompiledReads.Limit"/> for the object that has it).
    /// </summary>
    internal sealed class NestedBinding
    {
      private readonly Serializer _serializer;
      private readonly Type _type;
      private readonly int _count;
      private ReadPlan _plan; // made when a value is read: with CompileReadersAfter 0 it compiles its reader in its constructor
      private CompiledReads _order;

      internal NestedBinding(Serializer serializer, Type type, int count)
      {
        _serializer = serializer;
        _type = type;
        _count = count;
      }

      internal bool InOrder(ReadContext c)
      {
        CompiledReads order = _order;
        if (order is null)
        {
          _plan = _serializer.GetReadPlan(_type);
          Volatile.Write(ref _order, order = new CompiledReads(_serializer, _type, null, _plan.Props, false, false)); // only for its Limit; after the plan
        }
        if (!c.Schema)
          return true;
        PropReader[] bound = c.Bound.Binding(_plan);
        return bound != null && order.Limit(bound, c) == _count;
      }
    }

    private const int MaxNested = 4;

    /// <summary>
    /// The most items of an object read within another one: a header of one byte. Larger ones keep their own code (the calls are a small part of them, the code here is repeated for every property of the type).
    /// </summary>
    private const int MaxNestedItems = 15;

    /// <param name="level">1 for a value of the object being read</param>
    /// <returns>null when the property's reader reads the value</returns>
    [UnconditionalSuppressMessage("Trimming", "IL2070", Justification = TrimReasons.Fallback)]
    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = TrimReasons.Fallback)]
    private static Nested NestedOf(Serializer serializer, FullPropertyInfo info, int level)
    {
      Type type = Nullable.GetUnderlyingType(info.DeclaredType) ?? info.DeclaredType;
      if ((!type.IsValueType && level > 1) || !serializer.ReadsPlainly(type, info)) // one class deep: classes can contain themselves
        return null;
      ConstructorInfo constructor = null;
      if (!type.IsValueType && (constructor = type.GetConstructor(Type.EmptyTypes)) is null)
        return null;

      // From the properties, not from the type's plan: that compiles its reader when it is made with CompileReadersAfter 0, and a class can lead back to the one being compiled
      FullPropertyInfo[] infos = FullPropertyInfo.GetSerializedProps(type, serializer.Options);
      if (infos.Length == 0 || infos.Length > MaxNestedItems)
        return null;
      Nested nested = new Nested() { Type = type, Members = new Member[infos.Length], Constructor = constructor };
      for (int t = 0; t < infos.Length; t++)
      {
        FullPropertyInfo item = infos[t];
        if (item.IsComputed || item.MemberConverter != null || !CanSet(item.Member) || !item.Member.DeclaringType.IsAssignableFrom(type) || Population.Of(item, serializer.Options) != MemberPopulation.Replace)
          return null;
        GeneratedKind kind = serializer.ReadKind(item.DeclaredType);
        Member member = new Member(item.Member, item.DeclaredType, kind, item.CustomAttributes.ContainsKey(nameof(DefaultValueAttribute)));
        if (!IsNumber(kind))
        {
          if (kind != GeneratedKind.None || level == MaxNested || (member.Nested = NestedOf(serializer, item, level + 1)) is null)
            return null;
          nested.Levels = Math.Max(nested.Levels, member.Nested.Levels + 1);
        }
        nested.Members[t] = member;
      }
      if (serializer.Options._useIndexedSchema)
      {
        nested.Binding = new NestedBinding(serializer, type, infos.Length);
        nested.Keys = IndexKeys(serializer, infos.Length);
      }
      else
      {
        nested.Keys = new byte[infos.Length][];
        for (int t = 0; t < infos.Length; t++)
          nested.Keys[t] = Key(MsgPackOptions.StringEncoding.GetBytes(infos[t].WrittenName ?? infos[t].Name)); // PropReader.NameBytes
      }
      return nested;
    }

    /// <summary>
    /// The kinds <see cref="MsgPackReadRun"/> reads.
    /// </summary>
    private static bool IsNumber(GeneratedKind kind)
    {
      switch (kind)
      {
        case GeneratedKind.Boolean:
        case GeneratedKind.SByte:
        case GeneratedKind.Int16:
        case GeneratedKind.Int32:
        case GeneratedKind.Int64:
        case GeneratedKind.Byte:
        case GeneratedKind.UInt16:
        case GeneratedKind.UInt32:
        case GeneratedKind.UInt64:
        case GeneratedKind.Char:
        case GeneratedKind.Single:
        case GeneratedKind.Double:
        case GeneratedKind.TimeSpan:
        case GeneratedKind.Enum: return true;
        default: return false;
      }
    }

    #endregion

    /// <returns>The code for the plan's properties, with the reader of the options' layout compiled; null when this type is not compiled (nothing to gain: no property this code reads itself)</returns>
    /// <param name="props">The plan's readers (each has its position as <see cref="PropReader.CompiledId"/>)</param>
    /// <exception cref="Exception">The reader could not be compiled</exception>
    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = Reason)]
    [UnconditionalSuppressMessage("Trimming", "IL2055", Justification = TrimReasons.Fallback)]
    [UnconditionalSuppressMessage("Trimming", "IL2070", Justification = TrimReasons.Fallback)] // CompiledStructReader's struct constraint asks for a parameterless constructor, none is called
    [UnconditionalSuppressMessage("Trimming", "IL2071", Justification = TrimReasons.Fallback)]
    internal static GeneratedObjectCode Create(Serializer serializer, Type type, FullPropertyInfo[] infos, PropReader[] props)
    {
      if (type.ContainsGenericParameters || type.IsAbstract || type.IsInterface)
        return null;

      Member[] members = new Member[infos.Length];
      bool any = false;
      for (int t = 0; t < infos.Length; t++)
      {
        FullPropertyInfo info = infos[t];
        MemberInfo member = info.Member;
        Type memberType = info.DeclaredType;
        GeneratedKind kind = GeneratedKind.None;
        if (!info.IsComputed && CanSet(member) && member.DeclaringType.IsAssignableFrom(type) && info.MemberConverter is null && !(props[t] is PopulatePropReader)) // a member's own converter, a populated member: its PropReader
          kind = serializer.ReadKind(memberType);
        members[t] = new Member(member, memberType, kind, info.CustomAttributes.ContainsKey(nameof(DefaultValueAttribute)));
        if (kind == GeneratedKind.None && !info.IsComputed && CanSet(member) && member.DeclaringType.IsAssignableFrom(type) && !(props[t] is PopulatePropReader))
          members[t].Nested = NestedOf(serializer, info, 1);
        any |= kind != GeneratedKind.None || members[t].Nested != null;
      }
      if (!any)
        return null;

      bool names = !serializer.Options._useIndexedSchema;
      CompiledReads reads = new CompiledReads(serializer, type, members, props, serializer.CompileReadersAfter == 0, names);
      Type codeType = (type.IsValueType ? typeof(CompiledStructReader<>) : typeof(CompiledObjectReader<>)).MakeGenericType(type);
      GeneratedObjectCode code = (GeneratedObjectCode)Activator.CreateInstance(codeType, new object[] { reads });
      ((ICompiledReader)code).Compile(serializer.Options._objectLayout != ObjectLayout.Array);
      return code; // the other layout (also arrays read by a serializer of maps with names) when its first object is read
    }

    /// <summary>
    /// The reader of a type created by the constructor that takes its values (<see cref="CompiledValuesReader"/>): the properties the parameters take are read into typed locals (the values of the
    /// types this code reads itself as <see cref="Create"/>'s code, the others by the typed reader of their type), the constructor is called by a `new` expression, the other properties are left to
    /// their <see cref="ArgumentReader"/>s (set after the constructor, as the runtime's loop sets the ones read before it).
    /// </summary>
    /// <returns>Null when this type is not compiled: more than 63 parameters (they share a bit, ArgumentReader.Bit), a parameter whose type is not its property's, a reader that is not typed</returns>
    /// <exception cref="Exception">The reader could not be compiled</exception>
    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = Reason)]
    internal static GeneratedObjectCode CreateWithValues(Serializer serializer, Type type, FullPropertyInfo[] infos, PropReader[] props, ConstructorPlan plan)
    {
      ConstructorInfo constructor = plan.Constructor.WithValues;
      ParameterInfo[] parameters = constructor.GetParameters();
      if (type.ContainsGenericParameters || parameters.Length > 63)
        return null;
      for (int t = parameters.Length - 1; t >= 0; t--)
        if (parameters[t].ParameterType.IsByRef || parameters[t].ParameterType.IsPointer)
          return null;

      Member[] members = new Member[infos.Length];
      bool any = false;
      int afterBit = parameters.Length; // the bits of the properties set after the constructor follow the parameters' (ConstructorValues.Awaited has the parameters' only)
      for (int t = 0; t < infos.Length; t++)
      {
        FullPropertyInfo info = infos[t];
        ArgumentReader argument = props[t] as ArgumentReader;
        if (argument is null) // computed (ComputedPropReader)
        {
          members[t] = new Member(info.Member, info.DeclaredType, GeneratedKind.None, false);
          continue;
        }
        if (!argument.IsParameter) // set after the constructor: by this code when it reads the value itself (a class; a struct would be set in a copy), otherwise by its ArgumentReader
        {
          GeneratedKind afterKind = GeneratedKind.None;
          if (!type.IsValueType && afterBit < 64 && CanSet(info.Member) && info.Member.DeclaringType.IsAssignableFrom(type) && info.MemberConverter is null)
            afterKind = serializer.ReadKind(info.DeclaredType);
          Member after = new Member(info.Member, info.DeclaredType, afterKind, info.CustomAttributes.ContainsKey(nameof(DefaultValueAttribute)));
          if (afterKind != GeneratedKind.None)
          {
            after.After = Expression.Variable(info.DeclaredType, "s" + argument.Index);
            after.AfterIndex = argument.Index;
            after.Bit = 1UL << afterBit++;
          }
          members[t] = after;
          continue;
        }
        Type parameterType = parameters[argument.Index].ParameterType;
        ValueReader reader = argument.Reader();
        if (parameterType != info.DeclaredType || !typeof(ValueReader<>).MakeGenericType(parameterType).IsInstanceOfType(reader))
          return null;
        GeneratedKind kind = info.MemberConverter is null ? serializer.ReadKind(parameterType) : GeneratedKind.None; // a member's own converter: its reader
        Member member = new Member(info.Member, parameterType, kind, info.CustomAttributes.ContainsKey(nameof(DefaultValueAttribute)));
        member.Argument = Expression.Variable(parameterType, "a" + argument.Index);
        member.ArgumentIndex = argument.Index;
        member.Bit = argument.Bit;
        member.Reader = reader;
        member.Property = info;
        member.Nil = argument.Nil;
        if (kind == GeneratedKind.None)
          member.Nested = NestedOf(serializer, info, 1);
        members[t] = member;
        any = true;
      }
      if (!any)
        return null;

      bool names = !serializer.Options._useIndexedSchema;
      CompiledReads reads = new CompiledReads(serializer, type, members, props, serializer.CompileReadersAfter == 0, names);
      CompiledValuesReader code = new CompiledValuesReader(reads, plan);
      code.Compile(serializer.Options._objectLayout != ObjectLayout.Array);
      return code;
    }

    /// <summary>
    /// An instance property with a setter or a field that is not readonly: what an expression assigns (whatever its visibility; init-only setters too).
    /// </summary>
    private static bool CanSet(MemberInfo member)
    {
      if (member is FieldInfo field)
        return !field.IsStatic && !field.IsInitOnly && !field.IsLiteral;
      PropertyInfo property = member as PropertyInfo;
      if (property is null || property.GetIndexParameters().Length != 0)
        return false;
      MethodInfo set = property.GetSetMethod(true);
      return set != null && !set.IsStatic;
    }

    #region The runtime's loops (what the compiled code does not read)

    private static readonly MethodInfo EntriesMethod = typeof(CompiledReader).GetMethod(nameof(Entries), BindingFlags.Static | BindingFlags.NonPublic, null,
      new[] { typeof(ReadContext), typeof(object), typeof(ReadPlan), typeof(PropReader[]), typeof(int), typeof(int) }, null);

    /// <summary>
    /// The values of an array from position <paramref name="from"/> on, as ObjectReader.ReadPositional's loop reads them.
    /// </summary>
    internal static void Rest(ReadContext c, object target, PropReader[] props, int from, int items)
    {
      for (int t = from; t < items; t++)
      {
        if (t >= props.Length || props[t] is null)
          c.R.Skip(c.Depth); // not a property of this type (added by a newer writer, or ignored here)
        else if (c.R.TryReadNil())
          props[t].ReadNil(target);
        else
          props[t].Read(c, target);
      }
    }

    /// <summary>
    /// <see cref="Rest(ReadContext, object, PropReader[], int, int)"/> for a struct by reference.
    /// </summary>
    internal static void Rest<T>(ReadContext c, ref T target, PropReader[] props, int from, int items)
    {
      for (int t = from; t < items; t++)
      {
        if (t >= props.Length || props[t] is null)
          c.R.Skip(c.Depth);
        else if (c.R.TryReadNil())
          GeneratedIO.ReadNil(props[t], ref target);
        else
          GeneratedIO.Read(props[t], c, ref target);
      }
    }

    /// <summary>
    /// The entries of a map, as ObjectReader.Read's loop reads them.
    /// </summary>
    /// <returns>false on a key that loop does not read: the object is read again from its start</returns>
    internal static bool Entries(ReadContext c, object target, ReadPlan plan, PropReader[] bound, int count)
    {
      return Entries(c, target, plan, bound, count, 0);
    }

    /// <param name="next">Keys by name: the property the search for the next key starts at (ReadPlan.FindByName)</param>
    internal static bool Entries(ReadContext c, object target, ReadPlan plan, PropReader[] bound, int count, int next)
    {
      for (int t = 0; t < count; t++)
      {
        if (!GeneratedIO.TryReadKey(c, plan, bound, ref next, out PropReader prop))
          return false;
        if (prop is null)
          c.R.Skip(c.Depth); // not a property of this type (removed, or ignored here)
        else
          prop.Read(c, target);
      }
      return true;
    }

    /// <summary>
    /// <see cref="Entries(ReadContext, object, ReadPlan, PropReader[], int)"/> for a struct by reference.
    /// </summary>
    internal static bool Entries<T>(ReadContext c, ref T target, ReadPlan plan, PropReader[] bound, int count)
    {
      return Entries(c, ref target, plan, bound, count, 0);
    }

    /// <inheritdoc cref="Entries(ReadContext, object, ReadPlan, PropReader[], int, int)"/>
    internal static bool Entries<T>(ReadContext c, ref T target, ReadPlan plan, PropReader[] bound, int count, int next)
    {
      for (int t = 0; t < count; t++)
      {
        if (!GeneratedIO.TryReadKey(c, plan, bound, ref next, out PropReader prop))
          return false;
        if (prop is null)
          c.R.Skip(c.Depth);
        else
          GeneratedIO.Read(prop, c, ref target);
      }
      return true;
    }

    #endregion

    /// <summary>
    /// The values of an array by position (what ObjectReader.ReadPositional's loop and the generated ReadPositional do, for the first <c>items</c> positions, which are the plan's properties in its order):
    /// a nil sets the value the writer leaves out.
    /// </summary>
    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = Reason)]
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = Reason)]
    /// <param name="withValues">The type is created by this constructor with values (<see cref="CreateWithValues"/>, a <see cref="CompiledReadArguments"/>: at the end the object is created
    /// when the array ends, otherwise the values go to the runtime's loop), null otherwise</param>
    internal static TDelegate Positional<TDelegate>(Serializer serializer, Type type, bool byRef, Member[] members, ConstructorPlan withValues = null) where TDelegate : Delegate
    {
      Builder b = new Builder(type, byRef, members, withValues, serializer);
      ParameterExpression props = Expression.Parameter(typeof(PropReader[]), "props");
      ParameterExpression items = Expression.Parameter(typeof(int), "items");
      LabelTarget done = Expression.Label("done");

      List<Expression> body = new List<Expression>();
      body.Add(Expression.Assign(b.R, Expression.Field(b.C, nameof(ReadContext.R))));
      b.Start(body);
      if (b.Arguments)
        body.Add(b.InitArguments());
      for (int t = 0; t < members.Length; t++)
      {
        body.Add(Expression.IfThen(Expression.LessThanOrEqual(items, Expression.Constant(t)), Expression.Return(done)));
        body.Add(b.RunItem(t, Expression.ArrayIndex(props, Expression.Constant(t))));
      }
      body.Add(Expression.Label(done));
      body.Add(b.Store());
      if (!b.Arguments)
        return Expression.Lambda<TDelegate>(Expression.Block(typeof(void), b.Variables(), body), b.C, b.O, props, items, b.P).Compile();
      ParameterExpression finish = Expression.Parameter(typeof(bool), "finish");
      body.Add(Expression.IfThenElse(finish, b.Construct(), b.Spill()));
      return Expression.Lambda<TDelegate>(Expression.Block(typeof(void), b.Variables(), body), b.C, b.O, props, items, finish, b.P).Compile();
    }

    /// <summary>
    /// The entries of a map with the indexed schema that lists the properties in another order than the plan's, or not all of them (<see cref="CompiledReads.InOrder"/>), as ObjectReader.Read's loop
    /// and the generated ReadMap: a loop over the keys with a switch over the properties, as the generated code has it.
    /// A key that is an index into the schema as the writers write it (a positive fixint) is read here, any other key by <see cref="GeneratedIO.TryReadKey"/>: with that call per key
    /// maps were read slower than by the runtime's loop, where the JIT inlines the key's code.
    /// </summary>
    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = Reason)]
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = Reason)]
    /// <param name="withValues">The type is created by this constructor with values (<see cref="CreateWithValues"/>): every parameter has a case; a parameter's key seen before (a duplicate) hands
    /// the object to the runtime's loop, which calls the constructor when the last parameter is read and skips a parameter after that. Null otherwise</param>
    internal static TDelegate Map<TDelegate>(Type type, bool byRef, Member[] members, ConstructorPlan withValues = null) where TDelegate : Delegate
    {
      Builder b = new Builder(type, byRef, members, withValues);
      ParameterExpression plan = Expression.Parameter(typeof(ReadPlan), "plan");
      ParameterExpression bound = Expression.Parameter(typeof(PropReader[]), "bound");
      ParameterExpression count = Expression.Parameter(typeof(int), "count"); // counted down: the entries left
      ParameterExpression prop = Expression.Variable(typeof(PropReader), "prop");
      ParameterExpression pos = Expression.Variable(typeof(int), "pos");
      ParameterExpression index = Expression.Variable(typeof(int), "index");
      ParameterExpression next = Expression.Variable(typeof(int), "next"); // only for the call: the address of a local keeps it out of the registers
      ParameterExpression other = Expression.Variable(typeof(PropReader), "other");
      LabelTarget end = Expression.Label(typeof(bool), "end");
      LabelTarget again = Expression.Label("again");
      LabelTarget finish = Expression.Label("finish");
      Expression position = Expression.Field(b.R, nameof(MsgPackReader.Pos));
      MethodInfo tryReadKey = typeof(GeneratedIO).GetMethod(nameof(GeneratedIO.TryReadKey));
      MethodInfo skip = typeof(MsgPackReader).GetMethod(nameof(MsgPackReader.Skip));

      // prop = the property of the key; false for a key the runtime's way reads
      Expression otherKey = Expression.Block(
        Expression.IfThen(Expression.Not(Expression.Call(tryReadKey, b.C, plan, bound, next, other)), Expression.Return(end, Expression.Constant(false))),
        Expression.Assign(prop, other));
      Expression key = Expression.Block(
        Expression.Assign(pos, position),
        Expression.IfThenElse(
          Expression.AndAlso(Expression.LessThan(pos, Expression.Field(b.R, nameof(MsgPackReader.End))),
            Expression.AndAlso(Expression.LessThan(Expression.Assign(index, Expression.Convert(Expression.ArrayIndex(Expression.Field(b.R, nameof(MsgPackReader.Buf)), pos), typeof(int))), Expression.ArrayLength(bound)),
              Expression.LessThanOrEqual(index, Expression.Constant(0x7F)))), // a positive fixint: the index of a property of the schema's entry
          Expression.Block(Expression.Assign(position, Expression.Add(pos, Expression.Constant(1))), Expression.Assign(prop, Expression.ArrayIndex(bound, index))),
          otherKey));

      List<SwitchCase> cases = new List<SwitchCase>();
      for (int t = 0; t < members.Length; t++)
      {
        Member member = members[t];
        if (member.Argument != null) // a duplicate: the runtime's loop from here (the value of this key, then the entries left)
          cases.Add(Expression.SwitchCase(Expression.IfThenElse(Expression.NotEqual(Expression.And(b.Seen, Expression.Constant(member.Bit)), Expression.Constant(0UL)),
            Expression.Return(end, Expression.Block(b.Spill(), b.Runtime(prop), Expression.Call(EntriesMethod, b.C, b.O, plan, bound, count, Expression.Constant(0)))),
            Expression.Block(typeof(void), b.Entry(t, prop))), Expression.Constant(t)));
        else if (member.Kind != GeneratedKind.None)
          cases.Add(Expression.SwitchCase(Expression.Block(typeof(void), b.Entry(t, prop)), Expression.Constant(t)));
      }

      List<Expression> loop = new List<Expression>();
      loop.Add(Expression.IfThen(Expression.Equal(count, Expression.Constant(0)), b.Arguments ? (Expression)Expression.Goto(finish) : Expression.Return(end, Expression.Constant(true))));
      loop.Add(Expression.PreDecrementAssign(count));
      loop.Add(key);
      loop.Add(Expression.IfThen(Expression.Equal(prop, Expression.Constant(null, typeof(PropReader))),
        Expression.Block(Expression.Call(b.R, skip, Expression.Field(b.C, nameof(ReadContext.Depth))), Expression.Continue(again)))); // not a property of this type (removed, or ignored here)
      loop.Add(Expression.Switch(typeof(void), Expression.Field(prop, nameof(PropReader.CompiledId)), Expression.Block(typeof(void), b.Runtime(prop)), null, cases));

      List<Expression> body = new List<Expression>();
      body.Add(Expression.Assign(b.R, Expression.Field(b.C, nameof(ReadContext.R))));
      if (b.Arguments)
        body.Add(b.InitArguments());
      body.Add(Expression.Assign(next, Expression.Constant(0)));
      body.Add(Expression.Loop(Expression.Block(typeof(void), loop), null, again));
      if (b.Arguments)
      {
        body.Add(Expression.Label(finish));
        body.Add(b.Construct());
      }
      body.Add(Expression.Label(end, Expression.Constant(true)));

      List<ParameterExpression> variables = b.Variables();
      variables.Add(prop);
      variables.Add(pos);
      variables.Add(index);
      variables.Add(next);
      variables.Add(other);
      return Expression.Lambda<TDelegate>(Expression.Block(typeof(bool), variables, body), b.C, b.O, plan, bound, count, b.P).Compile();
    }

    /// <summary>
    /// The entries of a map, straight-line (keyed by names, or by the positions of the indexed schema: <see cref="CompiledReads.Indexed"/>): the code of property t reads the next entry when its key is the key of property t (the writers write the keys in the plan's order,
    /// FilterDefaultValues leaves some out), the key compared as constants (<see cref="GeneratedIO.KeyIs"/>: no call and no loop per key; the source generator writes the same code). The entries after the first key that is not the next property's
    /// (another order, a property this class does not have, another string header, a key that makes the object be read again) are read by the runtime's loop (<see cref="Entries(ReadContext, object, ReadPlan, PropReader[], int, int)"/>).
    /// </summary>
    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = Reason)]
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = Reason)]
    [UnconditionalSuppressMessage("Trimming", "IL2060", Justification = Reason)]
    /// <param name="withValues">The type is created by this constructor with values (<see cref="CreateWithValues"/>): created when the last entry is read here, otherwise the values go to the
    /// runtime's loop with the entries left. Null otherwise</param>
    internal static TDelegate InSequence<TDelegate>(CompiledReads reads, bool byRef, ConstructorPlan withValues = null) where TDelegate : Delegate
    {
      Serializer serializer = reads.Serializer;
      Type type = reads.Type;
      Member[] members = reads.Members;
      byte[][] keys = reads.Keys; // of each property (Key, IndexKeys)
      bool names = !reads.Indexed;
      Builder b = new Builder(type, byRef, members, withValues, serializer);
      ParameterExpression plan = Expression.Parameter(typeof(ReadPlan), "plan");
      ParameterExpression bound = Expression.Parameter(typeof(PropReader[]), "bound");
      ParameterExpression count = Expression.Parameter(typeof(int), "count"); // counted down: the entries left
      ParameterExpression next = Expression.Variable(typeof(int), "next");
      LabelTarget end = Expression.Label(typeof(bool), "end");
      LabelTarget finish = Expression.Label("finish");
      Expression props = Expression.Field(plan, nameof(ReadPlan.Props));
      MethodInfo entries = byRef
        ? typeof(CompiledReader).GetMethods(BindingFlags.Static | BindingFlags.NonPublic).First(m => m.Name == nameof(Entries) && m.IsGenericMethodDefinition && m.GetParameters().Length == 6).MakeGenericMethod(type)
        : EntriesMethod;
      Expression allRead = Expression.Goto(finish);

      List<Expression> body = new List<Expression>();
      body.Add(Expression.Assign(b.R, Expression.Field(b.C, nameof(ReadContext.R))));
      if (b.Arguments)
        body.Add(b.InitArguments());
      body.Add(Expression.Assign(next, Expression.Constant(0)));
      if (names) // (CompiledReads.InOrder looked at it)
        body.Add(Expression.IfThen(Expression.Field(b.C, nameof(ReadContext.Schema)), Expression.Return(end, Expression.Call(entries, b.C, b.O, plan, bound, count, next)))); // not data this code is compiled for (nothing read: no values to hand over)
      b.Start(body);
      for (int t = 0; t < members.Length; t++)
      {
        body.Add(Expression.IfThen(Expression.Equal(count, Expression.Constant(0)), allRead));
        body.Add(Expression.IfThen(b.KeyIs(b.At, keys[t]), Expression.Block(typeof(void),
          Expression.AddAssign(b.At, Expression.Constant(keys[t].Length)),
          Expression.PreDecrementAssign(count),
          names ? (Expression)Expression.Assign(next, Expression.Constant(t + 1)) : Expression.Empty(), // where the search for the next name starts
          Expression.Block(typeof(void), b.RunEntry(t, Expression.ArrayIndex(props, Expression.Constant(t)))))));
      }
      body.Add(Expression.Label(finish));
      body.Add(b.Store());
      Expression others = Expression.Call(entries, b.C, b.O, plan, bound, count, next); // the entries left
      body.Add(Expression.IfThen(Expression.NotEqual(count, Expression.Constant(0)), Expression.Return(end, b.Arguments ? Expression.Block(b.Spill(), others) : others)));
      if (b.Arguments)
        body.Add(b.Construct());
      body.Add(Expression.Label(end, Expression.Constant(true)));

      List<ParameterExpression> variables = b.Variables();
      variables.Add(next);
      return Expression.Lambda<TDelegate>(Expression.Block(typeof(bool), variables, body), b.C, b.O, plan, bound, count, b.P).Compile();
    }

    /// <summary>
    /// A key as the writers write a property's name: the header of a string in its smallest format (MsgPackWriter), then the UTF-8 bytes.
    /// </summary>
    internal static byte[] Key(byte[] name)
    {
      int header = name.Length < 32 ? 1 : name.Length <= byte.MaxValue ? 2 : name.Length <= ushort.MaxValue ? 3 : 5;
      byte[] key = new byte[header + name.Length];
      if (header == 1)
        key[0] = (byte)(0xA0 | name.Length);
      else if (header == 2)
      {
        key[0] = 0xD9;
        key[1] = (byte)name.Length;
      }
      else if (header == 3)
      {
        key[0] = 0xDA;
        key[1] = (byte)(name.Length >> 8);
        key[2] = (byte)name.Length;
      }
      else
      {
        key[0] = 0xDB;
        for (int t = 0; t < 4; t++)
          key[1 + t] = (byte)(name.Length >> (24 - 8 * t));
      }
      Buffer.BlockCopy(name, 0, key, header, name.Length);
      return key;
    }

    /// <summary>
    /// The keys of maps with the indexed schema: the positions, as the writers write them with these options.
    /// </summary>
    internal static byte[][] IndexKeys(Serializer serializer, int count)
    {
      byte[][] keys = new byte[count][];
      for (int t = 0; t < count; t++)
        keys[t] = serializer.EncodeKey(t);
      return keys;
    }

    /// <summary>
    /// The size of the words <see cref="GeneratedIO.KeyIs"/> compares for a key of <paramref name="length"/> bytes.
    /// </summary>
    private static int WordSize(int length)
    {
      return length >= 8 ? 8 : length >= 4 ? 4 : length >= 2 ? 2 : 1;
    }

    /// <summary>
    /// The word of <see cref="WordSize"/> bytes of the key at <paramref name="offset"/>, little-endian (as <see cref="GeneratedIO.KeyIs"/> reads the data; LsMsgPack.Generator's Emitter.Word), 0 past the key's end.
    /// </summary>
    private static ulong Word(byte[] key, int offset)
    {
      int size = WordSize(key.Length);
      if (offset + size > key.Length)
        return 0;
      ulong word = 0;
      for (int t = size - 1; t >= 0; t--)
        word = (word << 8) | key[offset + t];
      return word;
    }

    /// <summary>
    /// The expressions of one compiled reader.
    /// </summary>
    private sealed class Builder
    {
      private static readonly MethodInfo ReadMethod = typeof(PropReader).GetMethod(nameof(PropReader.Read), new Type[] { typeof(ReadContext), typeof(object) });
      private static readonly MethodInfo ReadNilMethod = typeof(PropReader).GetMethod(nameof(PropReader.ReadNil), new Type[] { typeof(object) });
      private static readonly MethodInfo ReadRefMethod = typeof(GeneratedIO).GetMethod(nameof(GeneratedIO.Read));
      private static readonly MethodInfo ReadNilRefMethod = typeof(GeneratedIO).GetMethod(nameof(GeneratedIO.ReadNil));
      private static readonly MethodInfo TryReadNilMethod = typeof(MsgPackReader).GetMethod(nameof(MsgPackReader.TryReadNil));
      private static readonly MethodInfo TryReadDecimalMethod = typeof(GeneratedIO).GetMethod(nameof(GeneratedIO.TryReadDecimal), new Type[] { typeof(MsgPackReader), typeof(GeneratedReadPlan), typeof(decimal).MakeByRefType() });
      private static readonly MethodInfo TryReadGuidMethod = typeof(GeneratedIO).GetMethod(nameof(GeneratedIO.TryReadGuid), new Type[] { typeof(MsgPackReader), typeof(GeneratedReadPlan), typeof(Guid).MakeByRefType() });

      internal readonly ParameterExpression C = Expression.Parameter(typeof(ReadContext), "c");
      internal readonly ParameterExpression O;
      internal readonly ParameterExpression P = Expression.Parameter(typeof(GeneratedReadPlan), "p");
      internal readonly ParameterExpression R = Expression.Variable(typeof(MsgPackReader), "r");

      private readonly Type _type;
      private readonly bool _byRef;
      private readonly Member[] _members;
      private readonly ParameterExpression _start = Expression.Variable(typeof(int), "start");
      private bool _usesStart;

      /// <summary>
      /// One local per value type (not per property): the method's locals are zeroed per call.
      /// </summary>
      private readonly Dictionary<Type, ParameterExpression> _values = new Dictionary<Type, ParameterExpression>();

      /// <summary>
      /// A constructor with values (<see cref="CreateWithValues"/>), null otherwise: <see cref="O"/> is its <see cref="ConstructorValues"/>.
      /// </summary>
      private readonly ConstructorPlan _plan;

      /// <summary>
      /// With <see cref="_plan"/>: the bits of the parameters read (<see cref="ConstructorPlan.Received"/>).
      /// </summary>
      internal readonly ParameterExpression Seen = Expression.Variable(typeof(ulong), "seen");

      /// <summary>
      /// With <see cref="_plan"/>: the local of each parameter whose property is read, by its position (null for the others: their initial value is a constant).
      /// </summary>
      private readonly ParameterExpression[] _arguments;

      /// <param name="serializer">For a reader with the position in a local (<see cref="Start"/>), null for the others</param>
      internal Builder(Type type, bool byRef, Member[] members, ConstructorPlan withValues = null, Serializer serializer = null)
      {
        _serializer = serializer;
        _type = type;
        _byRef = byRef;
        _members = members;
        _plan = withValues;
        if (withValues is null)
        {
          O = Expression.Parameter(byRef ? type.MakeByRefType() : type, "o");
          return;
        }
        O = Expression.Parameter(typeof(ConstructorValues), "o");
        _arguments = new ParameterExpression[withValues.Constructor.ParameterCount];
        for (int t = 0; t < members.Length; t++)
        {
          if (members[t].Argument != null)
          {
            _arguments[members[t].ArgumentIndex] = members[t].Argument;
            _parameterBits |= members[t].Bit;
          }
          else if (members[t].After != null)
            _after.Add(members[t]);
        }
      }

      /// <summary>
      /// With <see cref="_plan"/>: the properties set after the constructor by this code (<see cref="Member.After"/>).
      /// </summary>
      private readonly List<Member> _after = new List<Member>();

      /// <summary>
      /// The bits of the parameters in <see cref="Seen"/> (the others are properties set after the constructor).
      /// </summary>
      private readonly ulong _parameterBits;

      /// <summary>
      /// A reader for a constructor with values.
      /// </summary>
      internal bool Arguments { get { return _plan != null; } }

      internal List<ParameterExpression> Variables()
      {
        List<ParameterExpression> variables = new List<ParameterExpression>(_values.Values);
        variables.Add(R);
        if (_serializer != null)
        {
          variables.Add(_buffer);
          variables.Add(At);
          variables.Add(_end);
          variables.Add(_next);
          variables.AddRange(_nestedLocals.Values);
        }
        if (_usesStart)
          variables.Add(_start);
        if (_plan != null)
        {
          variables.Add(Seen);
          for (int t = 0; t < _arguments.Length; t++)
            if (_arguments[t] != null)
              variables.Add(_arguments[t]);
          for (int t = 0; t < _after.Count; t++)
            variables.Add(_after[t].After);
        }
        return variables;
      }

      /// <returns>A constant of the type (null is its default)</returns>
      private static Expression Typed(object value, Type type)
      {
        if (value is null || IsDefault(value))
          return Expression.Default(type);
        return Expression.Constant(value, type); // a struct other than a primitive or decimal is unboxed from the closure on every use
      }

      /// <summary>
      /// The default of a struct the expressions would load from the closure (the value a nil sets is usually that default): compared by its bits.
      /// </summary>
      private static bool IsDefault(object value)
      {
        if (value is DateTime date)
          return date.ToBinary() == 0; // Equals ignores the Kind
        if (value is Guid guid)
          return guid == Guid.Empty;
        if (value is TimeSpan span)
          return span.Ticks == 0;
        return false;
      }

      /// <summary>
      /// The locals of the parameters get their initial values (<see cref="ConstructorPlan.InitialOf"/>: the value a nil sets), none is seen.
      /// </summary>
      internal Expression InitArguments()
      {
        List<Expression> init = new List<Expression>();
        init.Add(Expression.Assign(Seen, Expression.Constant(0UL)));
        for (int t = 0; t < _arguments.Length; t++)
          if (_arguments[t] != null)
            init.Add(Expression.Assign(_arguments[t], Typed(_plan.InitialOf(t), _arguments[t].Type)));
        return Expression.Block(typeof(void), init);
      }

      /// <summary>
      /// The constructor called with the locals (an exception of it passes as it is), then the plan sets the other properties read (<see cref="ConstructorPlan.Constructed"/>).
      /// </summary>
      [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = Reason)]
      internal Expression Construct()
      {
        ConstructorInfo constructor = _plan.Constructor.WithValues;
        ParameterInfo[] parameters = constructor.GetParameters();
        Expression[] arguments = new Expression[parameters.Length];
        for (int t = 0; t < arguments.Length; t++)
          arguments[t] = _arguments[t] ?? Typed(_plan.InitialOf(t), parameters[t].ParameterType);
        MethodInfo constructed = typeof(ConstructorPlan).GetMethod(nameof(ConstructorPlan.Constructed), BindingFlags.Instance | BindingFlags.NonPublic);
        if (_after.Count == 0) // Constructed sets ConstructorValues.Created
          return Expression.Call(Expression.Constant(_plan), constructed, O, Expression.Convert(Expression.New(constructor, arguments), typeof(object))); // a struct: its box

        // A class: the properties read here are set after the ones the runtime's readers put in the collected values (Constructed: after OnDeserializing)
        ParameterExpression result = Expression.Variable(_type, "result");
        List<Expression> body = new List<Expression>();
        body.Add(Expression.Assign(result, Expression.New(constructor, arguments)));
        body.Add(Expression.Call(Expression.Constant(_plan), constructed, O, result));
        for (int t = 0; t < _after.Count; t++)
        {
          Member member = _after[t];
          body.Add(Expression.IfThen(Expression.NotEqual(Expression.And(Seen, Expression.Constant(member.Bit)), Expression.Constant(0UL)),
            Expression.Assign(Expression.MakeMemberAccess(result, member.Info), member.After)));
        }
        return Expression.Block(typeof(void), new[] { result }, body);
      }

      /// <summary>
      /// The values of the parameters go to the collected values, for the runtime's loop that goes on (<see cref="ArgumentReader"/>s): the constructor is called there when the ones seen here
      /// were the last awaited.
      /// </summary>
      [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = Reason)]
      internal Expression Spill()
      {
        ParameterExpression values = Expression.Variable(typeof(object[]), "values");
        List<Expression> spill = new List<Expression>();
        spill.Add(Expression.Assign(values, Expression.Call(Expression.Constant(_plan), typeof(ConstructorPlan).GetMethod(nameof(ConstructorPlan.ValuesOf), BindingFlags.Instance | BindingFlags.NonPublic), O)));
        for (int t = 0; t < _arguments.Length; t++)
          if (_arguments[t] != null)
            spill.Add(Expression.Assign(Expression.ArrayAccess(values, Expression.Constant(t)), Expression.Convert(_arguments[t], typeof(object))));
        for (int t = 0; t < _after.Count; t++)
        {
          Member member = _after[t];
          spill.Add(Expression.IfThen(Expression.NotEqual(Expression.And(Seen, Expression.Constant(member.Bit)), Expression.Constant(0UL)),
            Expression.Assign(Expression.ArrayAccess(values, Expression.Constant(member.AfterIndex)), Expression.Convert(member.After, typeof(object)))));
        }
        spill.Add(Expression.Call(Expression.Constant(_plan), typeof(ConstructorPlan).GetMethod(nameof(ConstructorPlan.Received), BindingFlags.Instance | BindingFlags.NonPublic), O,
          Expression.And(Seen, Expression.Constant(_parameterBits)))); // the constructor is called when the last parameter awaited is among them
        return Expression.Block(typeof(void), new[] { values }, spill);
      }

      /// <summary>
      /// A parameter's value this code does not read itself: by the typed reader of its type, as ArgumentReader reads it (boxed).
      /// </summary>
      [UnconditionalSuppressMessage("AOT", "IL3050", Justification = Reason)]
      [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = Reason)]
      [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = Reason)]
      private Expression ReadArgument(Member member)
      {
        Type readerType = typeof(ValueReader<>).MakeGenericType(member.Type);
        MethodInfo read = readerType.GetMethod(nameof(ValueReader<int>.Read), BindingFlags.Instance | BindingFlags.NonPublic, null, new[] { typeof(ReadContext), typeof(FullPropertyInfo) }, null);
        return Expression.Block(typeof(void),
          Expression.Assign(member.Argument, Expression.Call(Expression.Constant(member.Reader, readerType), read, C, Expression.Constant(member.Property, typeof(FullPropertyInfo)))),
          Expression.OrAssign(Seen, Expression.Constant(member.Bit)));
      }

      /// <summary>
      /// What reads a value this code does not read itself: the parameter's typed reader, otherwise the property's reader.
      /// </summary>
      private Expression Fallback(Member member, Expression prop)
      {
        if (member.Argument != null)
          return ReadArgument(member);
        if (member.After != null) // the ArgumentReader puts it in the collected values: a value read here before it (a duplicate key) is not set after it
          return Expression.Block(typeof(void), Expression.AndAssign(Seen, Expression.Constant(~member.Bit)), Runtime(prop));
        return Runtime(prop);
      }

      private ParameterExpression Local(Type type)
      {
        if (!_values.TryGetValue(type, out ParameterExpression value))
          _values.Add(type, value = Expression.Variable(type, "v"));
        return value;
      }

      internal Expression TryReadNil()
      {
        return Expression.Call(R, TryReadNilMethod);
      }

      /// <summary>
      /// The property's reader reads the value (PropReader.Read; a struct by reference).
      /// </summary>
      [UnconditionalSuppressMessage("AOT", "IL3050", Justification = Reason)]
      [UnconditionalSuppressMessage("Trimming", "IL2060", Justification = Reason)]
      internal Expression Runtime(Expression prop)
      {
        if (_byRef)
          return Expression.Call(ReadRefMethod.MakeGenericMethod(_type), prop, C, O);
        return Expression.Call(prop, ReadMethod, C, O);
      }

      /// <summary>
      /// The property's reader sets the value of a nil of the array layout (PropReader.ReadNil).
      /// </summary>
      [UnconditionalSuppressMessage("AOT", "IL3050", Justification = Reason)]
      [UnconditionalSuppressMessage("Trimming", "IL2060", Justification = Reason)]
      private Expression RuntimeNil(Expression prop)
      {
        if (_byRef)
          return Expression.Call(ReadNilRefMethod.MakeGenericMethod(_type), prop, O);
        return Expression.Call(prop, ReadNilMethod, O);
      }

      #region The position in a local

      // The straight-line readers of arrays and maps have the buffer, the position and the end of the data in locals (MsgPackReadRun): a number is read without a call and a load and store of the
      // reader's position. What reads through the reader (strings, other types, values in other formats) gets the position stored before and loads it after.

      private readonly Serializer _serializer;
      private readonly ParameterExpression _buffer = Expression.Variable(typeof(byte[]), "b");
      private readonly ParameterExpression _end = Expression.Variable(typeof(int), "to");
      private readonly ParameterExpression _next = Expression.Variable(typeof(int), "after"); // the position after the number read, -1 when it is another format
      internal readonly ParameterExpression At = Expression.Variable(typeof(int), "at");
      private readonly Dictionary<string, ParameterExpression> _nestedLocals = new Dictionary<string, ParameterExpression>();

      [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = Reason)]
      internal void Start(List<Expression> body)
      {
        body.Add(Expression.Assign(_buffer, Expression.Field(R, nameof(MsgPackReader.Buf))));
        body.Add(Load());
        body.Add(Expression.Assign(_end, Expression.Call(typeof(MsgPackReadRun).GetMethod(nameof(MsgPackReadRun.EndOf)), R)));
      }

      [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = Reason)]
      private Expression Load()
      {
        return Expression.Assign(At, Expression.Field(R, nameof(MsgPackReader.Pos)));
      }

      [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = Reason)]
      internal Expression Store()
      {
        return Expression.Assign(Expression.Field(R, nameof(MsgPackReader.Pos)), At);
      }

      private Expression ThroughReader(Expression read)
      {
        return Expression.Block(typeof(void), Store(), read, Load());
      }

      private Expression IsNil()
      {
        return Expression.Call(typeof(MsgPackReadRun).GetMethod(nameof(MsgPackReadRun.IsNil)), _buffer, At, _end);
      }

      internal Expression KeyIs(Expression at, byte[] key)
      {
        return key.Length <= 32
          ? Expression.Call(typeof(MsgPackReadRun).GetMethod(nameof(MsgPackReadRun.KeyIs)), _buffer, at, _end, Expression.Constant(key.Length), Expression.Constant(Word(key, 0)), Expression.Constant(Word(key, 8)), Expression.Constant(Word(key, 16)),
            Expression.Constant(Word(key, key.Length - Math.Min(8, WordSize(key.Length)))))
          : Expression.Call(typeof(MsgPackReadRun).GetMethod(nameof(MsgPackReadRun.LongKeyIs)), _buffer, at, _end, Expression.Constant(key));
      }

      /// <summary>
      /// The item of an array: its value, or for a nil the value the writer leaves out.
      /// </summary>
      internal Expression RunItem(int position, Expression prop)
      {
        Member member = _members[position];
        bool number = IsNumber(member.Kind);
        if (!number && member.Nested is null)
          return Expression.IfThenElse(IsNil(), Expression.Block(typeof(void), Expression.PreIncrementAssign(At), Nil(position, prop)), ThroughReader(Value(position, prop, null)));

        Expression other = _plan != null
          ? ThroughReader(Expression.IfThenElse(TryReadNil(), Nil(position, prop), Fallback(member, prop)))
          : ByRuntime(nameof(GeneratedIO.Item), nameof(GeneratedIO.ItemByRef), prop);
        if (!number)
          return ReadNested(member, false, other);
        if (member.HasDefaultValue)
          return ReadNumber(member, At, other);
        return Nullable.GetUnderlyingType(member.Type) is null ? ReadNumber(member, At, NilOr(member, other)) : NilOr(member, ReadNumber(member, At, other));
      }

      /// <summary>
      /// The value of an entry of a map (<see cref="Entry"/>).
      /// </summary>
      internal Expression RunEntry(int position, Expression prop)
      {
        Member member = _members[position];
        bool number = IsNumber(member.Kind);
        if (!number && member.Nested is null)
          return ThroughReader(Entry(position, prop));

        Expression other = _plan != null
          ? ThroughReader(number ? Expression.IfThenElse(TryReadNil(), Set(member, Expression.Default(member.Type)), Fallback(member, prop)) : Fallback(member, prop))
          : ByRuntime(nameof(GeneratedIO.EntryValue), nameof(GeneratedIO.EntryValueByRef), prop);
        if (!number)
          return ReadNested(member, true, other);
        return Nullable.GetUnderlyingType(member.Type) is null ? ReadNumber(member, At, other) : NilOr(member, ReadNumber(member, At, other));
      }

      /// <summary>
      /// A nil sets the default of the type: the value the writer leaves out (without [DefaultValue]).
      /// </summary>
      private Expression NilOr(Member member, Expression read)
      {
        return Expression.IfThenElse(Expression.Call(typeof(MsgPackReadRun).GetMethod(nameof(MsgPackReadRun.Is)), _buffer, At, _end, Expression.Constant((byte)0xC0)),
          Expression.Block(typeof(void), Expression.PreIncrementAssign(At), Set(member, Expression.Default(member.Type))), read);
      }

      [UnconditionalSuppressMessage("AOT", "IL3050", Justification = Reason)]
      [UnconditionalSuppressMessage("Trimming", "IL2060", Justification = Reason)]
      private Expression ByRuntime(string method, string byRef, Expression prop)
      {
        MethodInfo read = typeof(GeneratedIO).GetMethod(_byRef ? byRef : method);
        return Expression.Assign(At, Expression.Call(_byRef ? read.MakeGenericMethod(_type) : read, C, O, prop, At));
      }

      /// <summary>
      /// A number at <paramref name="at"/>: set, and the position moved after it, when it is in a format of its type and in its range; otherwise <paramref name="other"/>.
      /// </summary>
      private Expression ReadNumber(Member member, ParameterExpression at, Expression other)
      {
        Expression read = Number(member, at, out Expression value);
        return Expression.IfThenElse(read, Expression.Block(typeof(void), Expression.Assign(at, _next), Set(member, value)), other);
      }

      /// <returns>The test: reads the number and assigns the position after it to <see cref="_next"/></returns>
      /// <param name="value">The value read, of the member's type (of the underlying one of a nullable)</param>
      [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = Reason)]
      private Expression Number(Member member, ParameterExpression at, out Expression value)
      {
        Type type = Nullable.GetUnderlyingType(member.Type) ?? member.Type;
        ParameterExpression v;
        switch (member.Kind)
        {
          case GeneratedKind.Boolean:
            value = v = Local(typeof(bool));
            return ReadBy(nameof(MsgPackReadRun.Bool), at, v, false);
          case GeneratedKind.Single:
            value = v = Local(typeof(float));
            return ReadBy(nameof(MsgPackReadRun.Single), at, v, true);
          case GeneratedKind.Double:
            value = v = Local(typeof(double));
            return ReadBy(nameof(MsgPackReadRun.Double), at, v, true);
          case GeneratedKind.UInt64:
            value = v = Local(typeof(ulong));
            return ReadBy(nameof(MsgPackReadRun.UInt64), at, v, true);
        }

        v = Local(typeof(long));
        Expression read = ReadBy(nameof(MsgPackReadRun.Int64), at, v, true);
        long min, max;
        switch (member.Kind)
        {
          case GeneratedKind.Int64:
            value = v;
            return read;
          case GeneratedKind.TimeSpan:
            value = Expression.New(typeof(TimeSpan).GetConstructor(new Type[] { typeof(long) }), v);
            return read;
          case GeneratedKind.Enum: // values out of range wrap around (EnumReader)
            value = Expression.Convert(Expression.Convert(v, Enum.GetUnderlyingType(type)), type);
            return read;
          case GeneratedKind.SByte: min = sbyte.MinValue; max = sbyte.MaxValue; break;
          case GeneratedKind.Int16: min = short.MinValue; max = short.MaxValue; break;
          case GeneratedKind.Int32: min = int.MinValue; max = int.MaxValue; break;
          case GeneratedKind.Byte: min = byte.MinValue; max = byte.MaxValue; break;
          case GeneratedKind.UInt16: min = ushort.MinValue; max = ushort.MaxValue; break;
          case GeneratedKind.UInt32: min = uint.MinValue; max = uint.MaxValue; break;
          case GeneratedKind.Char: min = char.MinValue; max = char.MaxValue; break;
          default: throw new InvalidOperationException("Not a number: " + member.Kind);
        }
        value = Expression.Convert(v, type);
        return Expression.AndAlso(read, Expression.AndAlso(Expression.GreaterThanOrEqual(v, Expression.Constant(min)), Expression.LessThanOrEqual(v, Expression.Constant(max)))); // out of range: the property's reader reports the overflow
      }

      private Expression ReadBy(string method, ParameterExpression at, ParameterExpression v, bool ordered)
      {
        MethodInfo read = typeof(MsgPackReadRun).GetMethod(method);
        Expression call = ordered
          ? Expression.Call(read, _buffer, at, _end, Expression.Constant(MsgPackWriter.LittleEndianFor(_serializer.Options)), v)
          : Expression.Call(read, _buffer, at, _end, v);
        return Expression.GreaterThanOrEqual(Expression.Assign(_next, call), Expression.Constant(0));
      }

      private ParameterExpression NestedLocal(string name, Type type)
      {
        name = type.FullName + " " + name;
        if (!_nestedLocals.TryGetValue(name, out ParameterExpression local))
          _nestedLocals.Add(name, local = Expression.Variable(type, "n"));
        return local;
      }

      /// <summary>
      /// An object read within this one (<see cref="Nested"/>): its values into locals, then what ObjectReader.Read does with it.
      /// </summary>
      /// <param name="other">Reads the value from where it starts when it is anything else than the writers write for the type</param>
      [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = Reason)]
      private Expression ReadNested(Member member, bool map, Expression other)
      {
        Nested nested = member.Nested;
        LabelTarget otherwise = Expression.Label("other");
        LabelTarget done = Expression.Label("read");
        ParameterExpression at = NestedLocal("at", typeof(int));
        List<Expression> body = new List<Expression>();
        // Before anything is read: MaxDepth (this object is counted in Depth), the readers of the objects within give the error
        body.Add(Expression.IfThen(Expression.GreaterThan(Expression.Add(Expression.Field(C, nameof(ReadContext.Depth)), Expression.Constant(nested.Levels)), Expression.Property(R, nameof(MsgPackReader.MaxDepth))), Expression.Goto(otherwise)));
        body.Add(Expression.Assign(at, At));
        List<Expression> counts = new List<Expression>();
        Expression value = ReadNested(body, nested, map, at, "", counts, otherwise);
        if (_serializer.Options._maxObjects != int.MaxValue || _serializer.Options._maxItems != int.MaxValue) // the limits, in the order the objects' readers count them (which do it when they read the value after all)
          for (int t = 0; t < counts.Count; t++)
            body.Add(Expression.Call(R, nameof(MsgPackReader.CountNested), null, counts[t]));
        body.Add(Expression.Assign(At, at));
        body.Add(Set(member, value));
        body.Add(Expression.Goto(done));
        body.Add(Expression.Label(otherwise));
        body.Add(other);
        body.Add(Expression.Label(done));
        return Expression.Block(typeof(void), body);
      }

      /// <param name="path">Where the object is in the one read here: its locals</param>
      /// <param name="counts">The number of items of each object, in the order of the data</param>
      /// <returns>The object: the local of a struct, or an expression that creates the class and sets its properties</returns>
      [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = Reason)]
      private Expression ReadNested(List<Expression> body, Nested nested, bool map, ParameterExpression at, string path, List<Expression> counts, LabelTarget otherwise)
      {
        Member[] members = nested.Members;
        bool isClass = nested.Constructor != null;
        ParameterExpression entries = null, seen = null;
        if (map)
        {
          entries = NestedLocal("entries" + path, typeof(int));
          ParameterExpression left = NestedLocal("left" + path, typeof(int));
          body.Add(Expression.Assign(entries, Expression.Call(typeof(MsgPackReadRun).GetMethod(nameof(MsgPackReadRun.ShortMap)), _buffer, at, _end)));
          body.Add(Expression.IfThen(Expression.LessThan(entries, Expression.Constant(0)), Expression.Goto(otherwise)));
          body.Add(Expression.Assign(left, entries));
          counts.Add(entries);
          entries = left;
          if (isClass)
            body.Add(Expression.Assign(seen = NestedLocal("seen" + path, typeof(int)), Expression.Constant(0)));
        }
        else
          body.Add(Expression.IfThen(Expression.Not(Expression.Call(typeof(MsgPackReadRun).GetMethod(nameof(MsgPackReadRun.Is)), _buffer, at, _end, Expression.Constant((byte)(0x90 | members.Length)))), Expression.Goto(otherwise)));
        if (nested.Binding != null)
          body.Add(Expression.IfThen(Expression.Not(Expression.Call(Expression.Constant(nested.Binding), typeof(NestedBinding).GetMethod(nameof(NestedBinding.InOrder), BindingFlags.Instance | BindingFlags.NonPublic), C)), Expression.Goto(otherwise)));
        if (!map)
          counts.Add(Expression.Constant(members.Length));
        body.Add(Expression.PreIncrementAssign(at));

        // A struct is a local itself: what was set in it when the value is read again after all is lost
        ParameterExpression result = isClass ? null : NestedLocal("value" + path, nested.Type);
        if (!isClass)
          body.Add(Expression.Assign(result, Expression.Default(nested.Type)));
        Expression[] values = new Expression[members.Length];
        for (int t = 0; t < members.Length; t++)
        {
          Member member = members[t];
          List<Expression> read = new List<Expression>();
          Expression value;
          if (member.Nested != null)
            value = ReadNested(read, member.Nested, map, at, path + "." + t, counts, otherwise);
          else
          {
            read.Add(Number(member, at, out value));
          }
          if (value.Type != member.Type)
            value = Expression.Convert(value, member.Type); // into a nullable
          Expression to = isClass ? (Expression)NestedLocal("v" + path + "." + t, member.Type) : Expression.MakeMemberAccess(result, member.Info);
          values[t] = to;
          Expression all;
          if (member.Nested != null)
          {
            read.Add(Expression.Assign(to, value));
            all = Expression.Block(typeof(void), read);
          }
          else // the number, or a nil: null, or the default the writer left out (with [DefaultValue] the property's reader knows it)
            all = Expression.IfThenElse(read[0], Expression.Block(typeof(void), Expression.Assign(at, _next), Expression.Assign(to, value)),
              member.HasDefaultValue ? (Expression)Expression.Goto(otherwise)
              : Expression.IfThenElse(Expression.Call(typeof(MsgPackReadRun).GetMethod(nameof(MsgPackReadRun.Is)), _buffer, at, _end, Expression.Constant((byte)0xC0)),
                Expression.Block(typeof(void), Expression.PreIncrementAssign(at), Expression.Assign(to, Expression.Default(member.Type))), Expression.Goto(otherwise)));
          if (seen != null)
            all = Expression.Block(typeof(void), all, Expression.OrAssign(seen, Expression.Constant(1 << t)));
          if (!map)
          {
            body.Add(all);
            continue;
          }
          body.Add(Expression.IfThen(Expression.AndAlso(Expression.NotEqual(entries, Expression.Constant(0)), KeyIs(at, nested.Keys[t])),
            Expression.Block(typeof(void), Expression.AddAssign(at, Expression.Constant(nested.Keys[t].Length)), Expression.PreDecrementAssign(entries), all)));
        }
        if (map) // other keys, or another order
          body.Add(Expression.IfThen(Expression.NotEqual(entries, Expression.Constant(0)), Expression.Goto(otherwise)));
        if (!isClass)
          return result;

        ParameterExpression made = NestedLocal("value" + path, nested.Type);
        List<Expression> create = new List<Expression> { Expression.Assign(made, Expression.New(nested.Constructor)) };
        for (int t = 0; t < members.Length; t++)
        {
          Expression set = Expression.Assign(Expression.MakeMemberAccess(made, members[t].Info), values[t]);
          create.Add(seen is null ? set : Expression.IfThen(Expression.NotEqual(Expression.And(seen, Expression.Constant(1 << t)), Expression.Constant(0)), set)); // others keep what the constructor gave them
        }
        create.Add(made);
        return Expression.Block(nested.Type, create);
      }

      #endregion

      private Expression Set(Member member, Expression value)
      {
        if (value.Type != member.Type)
          value = Expression.Convert(value, member.Type); // into a nullable
        if (member.Argument != null) // the parameter's local
          return Expression.Block(typeof(void), Expression.Assign(member.Argument, value), Expression.OrAssign(Seen, Expression.Constant(member.Bit)));
        if (member.After != null) // set after the constructor
          return Expression.Block(typeof(void), Expression.Assign(member.After, value), Expression.OrAssign(Seen, Expression.Constant(member.Bit)));
        return Expression.Assign(Expression.MakeMemberAccess(O, member.Info), value); // a property or field; a struct by reference
      }

      /// <summary>
      /// A nil in the array layout (it is read): the value the writer leaves out, which without a [DefaultValue] is the default of the type whatever the options are (FullPropertyInfo.NilValue).
      /// </summary>
      internal Expression Nil(int position, Expression prop)
      {
        Member member = _members[position];
        if (member.Argument != null) // the value of a nil (FullPropertyInfo.NilValue, also a [DefaultValue])
          return Expression.Block(typeof(void), Expression.Assign(member.Argument, Typed(member.Nil, member.Type)), Expression.OrAssign(Seen, Expression.Constant(member.Bit)));
        if (member.Kind == GeneratedKind.None || member.HasDefaultValue)
          return RuntimeNil(prop);
        return Set(member, Expression.Default(member.Type));
      }

      /// <summary>
      /// The value of an entry of a map: as <see cref="Value"/>, a nil sets the default of the type (as the readers of the types return it for a nil).
      /// </summary>
      internal Expression Entry(int position, Expression prop)
      {
        Member member = _members[position];
        if (member.Kind == GeneratedKind.None)
          return Fallback(member, prop);
        Expression nil = Set(member, Expression.Default(member.Type));
        if (Nullable.GetUnderlyingType(member.Type) != null)
          return Expression.IfThenElse(TryReadNil(), nil, Value(position, prop, null)); // usually null: before the value
        return Value(position, prop, Expression.IfThenElse(TryReadNil(), nil, Fallback(member, prop)));
      }

      /// <summary>
      /// The value at the reader's position (not a nil of the array layout): set when it is in the format the reader of its type reads directly, otherwise <paramref name="otherwise"/>
      /// (the position is where the value starts).
      /// </summary>
      /// <param name="otherwise">null: the property's reader reads it</param>
      [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = Reason)]
      internal Expression Value(int position, Expression prop, Expression otherwise)
      {
        Member member = _members[position];
        if (member.Kind == GeneratedKind.None)
          return Fallback(member, prop);
        if (otherwise is null)
          otherwise = Fallback(member, prop);

        Type type = Nullable.GetUnderlyingType(member.Type) ?? member.Type;
        switch (member.Kind)
        {
          case GeneratedKind.String: return Fast(member, nameof(MsgPackReader.TryReadString), typeof(string), null, otherwise);
          case GeneratedKind.Boolean: return Fast(member, nameof(MsgPackReader.TryReadBool), typeof(bool), null, otherwise);
          case GeneratedKind.Single: return Fast(member, nameof(MsgPackReader.TryReadSingle), typeof(float), null, otherwise);
          case GeneratedKind.Double: return Fast(member, nameof(MsgPackReader.TryReadDouble), typeof(double), null, otherwise);
          case GeneratedKind.Int64: return Fast(member, nameof(MsgPackReader.TryReadInt64), typeof(long), null, otherwise);
          case GeneratedKind.UInt64: return Fast(member, nameof(MsgPackReader.TryReadUInt64), typeof(ulong), null, otherwise);
          case GeneratedKind.DateTime: return Fast(member, nameof(MsgPackReader.TryReadDateTime), typeof(DateTime), null, otherwise);
          case GeneratedKind.TimeSpan: return Fast(member, nameof(MsgPackReader.TryReadInt64), typeof(long), v => Expression.New(typeof(TimeSpan).GetConstructor(new Type[] { typeof(long) }), v), otherwise);
          case GeneratedKind.Enum: // values out of range wrap around (EnumReader)
            return Fast(member, nameof(MsgPackReader.TryReadInt64), typeof(long), v => Expression.Convert(Expression.Convert(v, Enum.GetUnderlyingType(type)), type), otherwise);
          case GeneratedKind.Decimal: // the built-in extension, or the strings of DecimalFormat.String
            {
              ParameterExpression v = Local(typeof(decimal));
              return Expression.IfThenElse(Expression.Call(TryReadDecimalMethod, R, P, v), Set(member, v), otherwise);
            }
          case GeneratedKind.Guid: // bin 16, or also the strings of GuidFormat.String
            {
              ParameterExpression v = Local(typeof(Guid));
              return Expression.IfThenElse(Expression.Call(TryReadGuidMethod, R, P, v), Set(member, v), otherwise);
            }
          case GeneratedKind.SByte: return Ranged(member, type, sbyte.MinValue, sbyte.MaxValue, otherwise);
          case GeneratedKind.Int16: return Ranged(member, type, short.MinValue, short.MaxValue, otherwise);
          case GeneratedKind.Int32: return Ranged(member, type, int.MinValue, int.MaxValue, otherwise);
          case GeneratedKind.Byte: return Ranged(member, type, byte.MinValue, byte.MaxValue, otherwise);
          case GeneratedKind.UInt16: return Ranged(member, type, ushort.MinValue, ushort.MaxValue, otherwise);
          case GeneratedKind.UInt32: return Ranged(member, type, uint.MinValue, uint.MaxValue, otherwise);
          case GeneratedKind.Char: return Ranged(member, type, char.MinValue, char.MaxValue, otherwise);
        }
        throw new InvalidOperationException("Unknown kind " + member.Kind);
      }

      /// <summary>
      /// A typed read of <see cref="MsgPackReader"/>, which leaves the position where it was when the value is in another format.
      /// </summary>
      /// <param name="convert">Makes the member's value of the value read, null when it is the value</param>
      [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = Reason)]
      private Expression Fast(Member member, string method, Type read, Func<Expression, Expression> convert, Expression otherwise)
      {
        ParameterExpression v = Local(read);
        MethodInfo tryRead = typeof(MsgPackReader).GetMethod(method, new Type[] { read.MakeByRefType() });
        return Expression.IfThenElse(Expression.Call(R, tryRead, v), Set(member, convert is null ? v : convert(v)), otherwise);
      }

      /// <summary>
      /// An integer read as a long and checked (IntegerReader): out of range the position is restored, the property's reader reports the overflow as it does.
      /// </summary>
      [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = Reason)]
      private Expression Ranged(Member member, Type type, long min, long max, Expression otherwise)
      {
        _usesStart = true;
        ParameterExpression v = Local(typeof(long));
        MethodInfo tryRead = typeof(MsgPackReader).GetMethod(nameof(MsgPackReader.TryReadInt64), new Type[] { typeof(long).MakeByRefType() });
        Expression pos = Expression.Field(R, nameof(MsgPackReader.Pos));
        Expression inRange = Expression.AndAlso(Expression.Call(R, tryRead, v),
          Expression.AndAlso(Expression.GreaterThanOrEqual(v, Expression.Constant(min)), Expression.LessThanOrEqual(v, Expression.Constant(max))));
        return Expression.Block(
          Expression.Assign(_start, pos),
          Expression.IfThenElse(inRange, Set(member, Expression.Convert(v, type)), Expression.Block(Expression.Assign(pos, _start), otherwise)));
      }
    }
  }
}
