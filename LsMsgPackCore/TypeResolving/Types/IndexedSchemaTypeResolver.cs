using LsMsgPack.Meta;
using LsMsgPack.TypeResolving.Attributes;
using LsMsgPack.TypeResolving.Filters;
using LsMsgPack.TypeResolving.Interfaces;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.Serialization;
using System.Text;
using System.Xml.Serialization;

namespace LsMsgPack.TypeResolving.Types
{

  /// <summary>
  /// <para>Gives each included complex type a unique number as ID</para>
  /// <para>When deserializing, will lookup the name by the ID.</para>
  /// <para>Depends on other resolvers to resolve the Type by it's name (e.g. <see cref="WildGooseChaseResolver"/>)</para>
  /// <para>This should be the first resolver followed by one that can resolve by name.</para>
  /// <para>this is also a PropertyIdResolver, note that the same instance should be used.</para>
  /// </summary>
  public class IndexedSchemaTypeResolver : IMsgPackTypeResolver, IMsgPackPropertyIdResolver
  {
    [IgnoreDataMember]
    public int count { get { return ByTypeId.Count; } }

    [XmlElement("T")]
    [SerializeEnumerable(typeof(ComplexTypeDef), false)]
    public List<ComplexTypeDef> ByTypeId { get; set; } = new List<ComplexTypeDef>();

    [IgnoreDataMember]
    public Dictionary<Type, ComplexTypeDef> ByType { get; set; } = new Dictionary<Type, ComplexTypeDef>();


    /// <summary>
    /// A frozen schema is shared by the calls of a cached schema session (see <see cref="SchemaStore"/>) and must not change: adding to it throws <see cref="SchemaGrowthException"/>, the caller then extends a copy.
    /// </summary>
    internal bool IsFrozen { get; private set; }

    public ComplexTypeDef GetComplex(Type type, MsgPackOptions settings)
    {
      if (ByType.TryGetValue(type, out ComplexTypeDef complexSchemaBase))
        return complexSchemaBase;

      if (IsFrozen)
        throw SchemaGrowthException.Instance;

      ComplexTypeDef newEntry = new ComplexTypeDef(count, type, settings);
      ByType.Add(type, newEntry);
      ByTypeId.Add(newEntry);

      // The properties of a collection are only serialized when asked for (SerializeEnumerableAttribute.SerializeProperties, on the type or the property), so they are added once they are (see GetId)
      if (newEntry.IsCollection)
        return newEntry;

      // A type with a converter is written as its surrogate: its entry only names it (for a type id), the surrogate's type has its own
      if (settings.ConverterFor(type) != null)
        return newEntry;

      // Only the names are needed: the property id resolvers (not this one) only for the names they give (see FullPropertyInfo.SchemaName)
      FullPropertyInfo[] props = FullPropertyInfo.GetStaticallyIncludedProps(type, settings);
      newEntry.ParseProps(props, settings);

      return newEntry;
    }

    /// <summary>
    /// Sets the ids of the properties of a type (as <see cref="IMsgPackPropertyIdResolver.GetId"/> would) when its entry has the same names in the same order, so the id of each is its position:
    /// the entry was made from these properties (writing), or the writer had the same ones (reading).
    /// <para>For a session without other property id resolvers, see FullPropertyInfo.GetSerializedProps. False (nothing set) otherwise, or when two properties have the same name.</para>
    /// </summary>
    internal bool TryAssignIds(Type type, FullPropertyInfo[] props, MsgPackOptions settings)
    {
      if (props.Length == 0)
        return false;
      for (int t = 0; t < props.Length; t++)
        if (!props[t]._uniqueName)
          return false;

      if (!TryGetDef(type, out ComplexTypeDef def))
        def = GetComplex(type, settings); // as GetId does for the first property
      if (!ReferenceEquals(def.ParsedFrom, props))
      {
        // The same names (unique, as the properties' are), so the lookup GetId uses would give each its position
        List<string> names = def.Props;
        if (def.IsCollection || names.Count != props.Length)
          return false;
        for (int t = 0; t < props.Length; t++)
          if (!string.Equals(names[t], props[t].WrittenName, StringComparison.Ordinal))
            return false;
      }

      for (int t = 0; t < props.Length; t++)
      {
        object id = BoxedId(t);
        if (!ReferenceEquals(props[t].PropertyId, id)) // the instances of FullPropertyInfo.SharedIndexed have it already (shared by the sessions of several threads)
          props[t].PropertyId = id;
      }
      return true;
    }

    private static readonly object[] BoxedIds = CreateBoxedIds(256);

    private static object[] CreateBoxedIds(int count)
    {
      object[] boxed = new object[count];
      for (int t = 0; t < count; t++)
        boxed[t] = t;
      return boxed;
    }

    /// <summary>
    /// The index as an object, the small ones boxed once.
    /// </summary>
    internal static object BoxedId(int id)
    {
      return (uint)id < (uint)BoxedIds.Length ? BoxedIds[id] : id;
    }

    public object IdForType(Type type, FullPropertyInfo assignedTo, MsgPackOptions settings)
    {
      return GetComplex(type, settings).TypeId;
    }

    public Type Resolve(object typeId, Type assignedTo, FullPropertyInfo assignedToProp, Dictionary<object, object> properties, MsgPackOptions settings)
    {
      if (typeId is null || !NumericTypes.All.Contains(typeId.GetType())) // e.g. a name used by another resolver
        return null;

      decimal id = Convert.ToDecimal(typeId);
      if (id < 0 || id >= ByTypeId.Count || id != decimal.Truncate(id))
        return null;

      ComplexTypeDef def = ByTypeId[(int)id];

      if (def.Type != null)
        return def.Type;

      if (IsFrozen)
        throw SchemaGrowthException.Instance;

      // Not resolved when the schema was read (another assembly, or a name of several types): now the declared type helps
      Type type = ResolveTypeName(def.TypeName, assignedTo, settings);
      if (type is null)
        return PairedWith(def, assignedTo) ?? throw UnresolvedType(def, settings);
      def.Type = type;
      ByType[type] = def;
      return type;
    }

    /// <summary>
    /// A type id of a class the reader does not have: the one reader class that <see cref="BindReaderTypes"/> paired with its entry and fits where it goes, null when there is none.
    /// </summary>
    private Type PairedWith(ComplexTypeDef def, Type assignedTo)
    {
      Type target = assignedTo is null ? null : Nullable.GetUnderlyingType(assignedTo) ?? assignedTo;
      Type found = null;
      foreach (KeyValuePair<Type, ComplexTypeDef> entry in ByType)
      {
        if (!ReferenceEquals(entry.Value, def) || entry.Key.IsAbstract || entry.Key.IsInterface || (target != null && !target.IsAssignableFrom(entry.Key)))
          continue;
        if (found != null)
          return null;
        found = entry.Key;
      }
      return found;
    }

    /// <summary>
    /// The entry of the schema of a type that is read: the one its name was resolved to when the schema was read, otherwise an entry with its name (short or full) whose name was not resolved,
    /// e.g. a type of an assembly that was not known yet. In a schema read from data, otherwise the one entry with its name that was resolved to another type (see <see cref="EntryNamed"/>).
    /// </summary>
    /// <exception cref="SchemaGrowthException">When the entry is found by name in a frozen schema (a copy remembers it)</exception>
    internal bool TryGetDef(Type type, out ComplexTypeDef def)
    {
      if (ByType.TryGetValue(type, out def))
        return true;
      if (_unresolved > 0)
      {
        def = FindUnresolved(TypeResolver.GetTypeName(type, true)) ?? FindUnresolved(TypeResolver.GetTypeName(type, false));
        if (def != null)
        {
          if (IsFrozen)
            throw SchemaGrowthException.Instance;
          def.Type = type;
          ByType[type] = def;
          _unresolved--;
          return true;
        }
      }
      if (!_fromData)
        return false;

      def = EntryNamed(type);
      if (def is null)
        return false;
      if (IsFrozen)
        throw SchemaGrowthException.Instance;
      ByType[type] = def; // the entry keeps its own type, the reader's type shares it
      return true;
    }

    /// <summary>
    /// The schema was read from data (<see cref="FromBytes"/>): its entries may be paired by name with the reader's types (<see cref="EntryNamed"/>). Not a writer's schema, whose entries are its own.
    /// </summary>
    private bool _fromData;

    /// <summary>
    /// The entries by name, built at the first type without an entry (<see cref="EntryNamed"/>), with the number of entries it was built for; null as the value: two entries with that name.
    /// </summary>
    private KeyValuePair<int, Dictionary<string, ComplexTypeDef>> _byName;

    /// <summary>
    /// The one entry whose name is the name (short or full) of the type the reader needs, when that name was resolved to another type: type names are short by default and a process resolves
    /// a short name to one type, so "Vector3" may have become System.Numerics.Vector3 while this reader declares UnityEngine.Vector3 (docs/schema.md, "short type names").
    /// The type is the reader's (the declared type of a value, or the class a plan reads), never one the data picks: the entry only gives the names of its values.
    /// Null when no entry, or more than one, has the name.
    /// </summary>
    private ComplexTypeDef EntryNamed(Type type)
    {
      KeyValuePair<int, Dictionary<string, ComplexTypeDef>> byName = _byName;
      if (byName.Value is null || byName.Key != ByTypeId.Count)
      {
        Dictionary<string, ComplexTypeDef> names = new Dictionary<string, ComplexTypeDef>(ByTypeId.Count, StringComparer.Ordinal);
        for (int t = 0; t < ByTypeId.Count; t++)
        {
          ComplexTypeDef def = ByTypeId[t];
          if (def.TypeName != null)
            names[def.TypeName] = names.ContainsKey(def.TypeName) ? null : def;
        }
        _byName = byName = new KeyValuePair<int, Dictionary<string, ComplexTypeDef>>(ByTypeId.Count, names); // read by several threads when frozen: each builds the same
      }
      ComplexTypeDef found;
      if (!byName.Value.TryGetValue(TypeResolver.GetTypeName(type, false), out found) && !byName.Value.TryGetValue(TypeResolver.GetTypeName(type, true), out found))
        return null;
      return found != null && found.Type != null && found.Type != type && !found.IsCollection ? found : null;
    }

    private ComplexTypeDef FindUnresolved(string name)
    {
      ComplexTypeDef found = null;
      for (int t = 0; t < ByTypeId.Count; t++)
      {
        ComplexTypeDef def = ByTypeId[t];
        if (def.Type is null && string.Equals(def.TypeName, name, StringComparison.Ordinal))
        {
          if (found != null)
            return null; // two types of the writer with this (short) name: not this way
          found = def;
        }
      }
      return found;
    }

    /// <summary>
    /// The entries whose names were not resolved when the schema was read.
    /// </summary>
    private int _unresolved;

    /// <summary>
    /// A schema of version 2 read from the data: the entry of the objects the root holds (the root's class, or the elements' of a root collection), -1 when not known.
    /// </summary>
    internal int RootEntry = -1;

    /// <summary>
    /// A schema of version 2 read from the data: where the type of the root starts (SchemaBytes.TypeAt), -1 when not known.
    /// </summary>
    internal int RootTypeOffset = -1;

    // The root types BindReaderTypes was called for (the last one checked without a lookup)
    private volatile Type _lastBoundRoot;
    private ConcurrentDictionary<Type, bool> _boundRoots;

    /// <summary>
    /// The reader classes BindReaderTypes found for two or more of the writer's classes (so for none), with those writer classes: reported with the objects that are skipped (<see cref="SkipIfNoEntry"/>).
    /// </summary>
    private Dictionary<Type, Type[]> _ambiguous;

    /// <summary>
    /// The root type <see cref="BindReaderTypes"/> bound last (asked per call before its arguments are looked up).
    /// </summary>
    internal bool LastBoundRootIs(Type root)
    {
      return _lastBoundRoot == root;
    }

    /// <summary>
    /// Reading into other classes than the writer used (e.g. a DTO into an entity): the values of an object only say which property of the writer's class they are (an index into its entry),
    /// not which class that was. The root of the payload is the first entry of the schema (see <see cref="RootDef"/>), and the other classes follow from the properties both sides have:
    /// the writer's class of a property is the declared type of the writer's property with the same name (also of collection elements, dictionary values and nullables).
    /// A collection written as a map (<see cref="WrittenAsMap"/>: its properties) is an object of its own entry, its elements those of its content or of its properties.
    /// Classes are paired where both sides hold one object of them, or both a collection of them (see <see cref="Enqueue"/>).
    /// Adds an entry for each class that is read this way (the entry of the writer's class), so the values are matched by name. Does nothing when the root class is in the schema.
    /// <para>Without the writer's classes (their names are not resolved, e.g. a client of a server) the types of a schema of version 2 say which entries the properties hold (<see cref="ComplexTypeDef.ValueEntries"/>), and the root is its root entry;
    /// a schema of version 1 only pairs the root (the first entry).</para>
    /// <para>Once per root type and schema. A class that would get two different entries gets none (it is remembered for the report, see <see cref="SkipIfNoEntry"/>).</para>
    /// </summary>
    /// <param name="ignoreCase"><see cref="MsgPackOptions.PropertyNameCaseInsensitive"/>: a property of the reader without the exact name of one of the writer's follows the one whose name equals its name ignoring case</param>
    /// <param name="selection">The non-public properties and the fields the settings serialize (<see cref="FullPropertyInfo.SelectionOf"/>): followed too</param>
    /// <exception cref="SchemaGrowthException">When a frozen schema would get an entry (a copy remembers it)</exception>
    /// <param name="settings">The converters: a value of a type with one is its surrogate (its entry)</param>
    internal void BindReaderTypes(Type root, bool ignoreCase, MemberSelection selection, MsgPackOptions settings)
    {
      if (_lastBoundRoot == root)
        return;
      if (_boundRoots != null && _boundRoots.ContainsKey(root))
      {
        _lastBoundRoot = root;
        return;
      }

      Dictionary<Type, ComplexTypeDef> aliases = ReaderAliases(root, ignoreCase, selection, settings, out Dictionary<Type, Type[]> ambiguous);
      bool newAmbiguous = false;
      foreach (Type read in ambiguous.Keys)
        newAmbiguous |= _ambiguous is null || !_ambiguous.ContainsKey(read);
      if (aliases.Count > 0 || newAmbiguous)
      {
        if (IsFrozen)
          throw SchemaGrowthException.Instance;
        foreach (KeyValuePair<Type, ComplexTypeDef> alias in aliases)
          ByType[alias.Key] = alias.Value;
        foreach (KeyValuePair<Type, Type[]> conflict in ambiguous)
        {
          if (_ambiguous is null)
            _ambiguous = new Dictionary<Type, Type[]>();
          _ambiguous[conflict.Key] = conflict.Value;
        }
      }

      if (_boundRoots is null)
        _boundRoots = new ConcurrentDictionary<Type, bool>();
      _boundRoots.TryAdd(root, true);
      _lastBoundRoot = root;
    }

    /// <param name="ambiguous">The reader classes found for more than one writer class, with those writer classes</param>
    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = TrimReasons.ModelTypes)]
    private Dictionary<Type, ComplexTypeDef> ReaderAliases(Type root, bool ignoreCase, MemberSelection selection, MsgPackOptions settings, out Dictionary<Type, Type[]> ambiguous)
    {
      Dictionary<Type, ComplexTypeDef> aliases = new Dictionary<Type, ComplexTypeDef>();
      ambiguous = new Dictionary<Type, Type[]>();
      Type reader = ObjectTypeOf(root, null, settings, out bool readsElements);
      if (reader is null || ByTypeId.Count == 0 || HasOwnEntry(reader))
        return aliases;

      Dictionary<Type, List<ComplexTypeDef>> conflicts = new Dictionary<Type, List<ComplexTypeDef>>();
      HashSet<KeyValuePair<Type, ComplexTypeDef>> visited = new HashSet<KeyValuePair<Type, ComplexTypeDef>>();
      Queue<KeyValuePair<Type, ComplexTypeDef>> pairs = new Queue<KeyValuePair<Type, ComplexTypeDef>>();
      ComplexTypeDef start = RootDef(reader, selection, settings, out bool? writesElements);
      if (writesElements is null && start != null && start.Type != null && ValueConverter.IsCollection(reader))
        Enqueue(pairs, reader, false, start, true, settings); // the writer's root is an object of the first entry's class or a collection of them: both (a wrong one conflicts with what the properties pair)
      Enqueue(pairs, reader, readsElements, start, writesElements, settings);
      while (pairs.Count > 0)
      {
        KeyValuePair<Type, ComplexTypeDef> pair = pairs.Dequeue();
        Type read = pair.Key;
        ComplexTypeDef def = pair.Value;
        if (read == def.Type || !visited.Add(pair))
          continue;
        if ((def.IsCollection && def.Props.Count == 0) || HasOwnEntry(read))
          continue; // the entry of a collection written as its elements (a type id), or the reader's class has its own entry (and its own properties below it)

        if (aliases.TryGetValue(read, out ComplexTypeDef earlier) && !ReferenceEquals(earlier, def))
        {
          if (!conflicts.TryGetValue(read, out List<ComplexTypeDef> writers))
          {
            writers = new List<ComplexTypeDef>() { earlier };
            conflicts.Add(read, writers);
          }
          if (!writers.Contains(def))
            writers.Add(def);
        }
        aliases[read] = def;

        if (ValueConverter.IsCollection(read)) // a collection written as a map: its elements are the objects of the writer's content ({ "@": elements, ...properties })
        {
          Type element = ElementObjectTypeOf(read, settings);
          ComplexTypeDef content = element is null ? null : ContentOf(def, settings);
          if (content != null)
            pairs.Enqueue(new KeyValuePair<Type, ComplexTypeDef>(element, content));
        }

        MemberInfo[] readProps = FullPropertyInfo.GetMembers(read, selection);
        for (int t = 0; t < readProps.Length; t++)
        {
          MemberInfo readProp = readProps[t];
          Type readValue = ObjectTypeOf(WrittenTypeOf(readProp), EnumerableAttributeOf(readProp), settings, out bool readsMany);
          if (readValue is null)
            continue;
          ComplexTypeDef next = ValueDef(def, readProp.Name, ignoreCase, selection, settings, out bool? writesMany);
          Enqueue(pairs, readValue, readsMany, next, writesMany, settings);
        }
      }

      foreach (KeyValuePair<Type, List<ComplexTypeDef>> conflict in conflicts)
      {
        aliases.Remove(conflict.Key);
        List<ComplexTypeDef> writers = conflict.Value;
        List<Type> types = new List<Type>(writers.Count);
        for (int t = 0; t < writers.Count; t++)
          if (writers[t].Type != null)
            types.Add(writers[t].Type);
        ambiguous.Add(conflict.Key, types.ToArray());
      }
      return aliases;
    }

    /// <summary>
    /// Pairs the class of the objects a value of the reader holds with the writer's entry of the same place, where both hold one object of them or both a collection of them.
    /// Otherwise a collection of the reader where the writer had one object (a collection written as a map with its elements) takes the entry of that object's content,
    /// and a collection the reader writes as a map where the writer had a collection (its elements, an array) pairs its elements.
    /// </summary>
    /// <param name="readsElements">The reader's value is a collection of objects of <paramref name="read"/> (see <see cref="ObjectTypeOf"/>)</param>
    /// <param name="def">The writer's entry, null for none</param>
    /// <param name="writesElements">The writer's value is a collection of objects of <paramref name="def"/>; null when not known (a schema of version 1 without the writer's classes): as the reader's</param>
    private void Enqueue(Queue<KeyValuePair<Type, ComplexTypeDef>> pairs, Type read, bool readsElements, ComplexTypeDef def, bool? writesElements, MsgPackOptions settings)
    {
      if (read is null || def is null)
        return;
      bool writes = writesElements ?? readsElements;
      if (readsElements == writes)
      {
        pairs.Enqueue(new KeyValuePair<Type, ComplexTypeDef>(read, def));
        return;
      }
      if (readsElements)
      {
        ComplexTypeDef content = ContentOf(def, settings);
        if (content != null)
          pairs.Enqueue(new KeyValuePair<Type, ComplexTypeDef>(read, content));
        return;
      }
      Type element = ValueConverter.IsCollection(read) ? ElementObjectTypeOf(read, settings) : null;
      if (element != null)
        pairs.Enqueue(new KeyValuePair<Type, ComplexTypeDef>(element, def));
    }

    /// <summary>
    /// The entry of the root's value, and whether the root is a collection of its objects: the root entry of a schema of version 2, otherwise the first entry (the writer adds the entries depth first:
    /// the class of the root, or of the first element of a root collection; a collection written as a map is the root's class there too, an object of it), except where the entry of
    /// a collection written as a map follows the classes of its elements (see <see cref="RootAfterItsElements"/>). Without the writer's classes the first entry when it has properties (for a reader's collection: of its elements).
    /// </summary>
    /// <param name="reader">The class of the objects the reader's root holds (see <see cref="ObjectTypeOf"/>)</param>
    /// <param name="elements">The root is a collection of objects of the entry, null when not known (as the reader's; with the writer's classes, for a reader's collection written as a map: both)</param>
    private ComplexTypeDef RootDef(Type reader, MemberSelection selection, MsgPackOptions settings, out bool? elements)
    {
      elements = null;
      if (RootEntry >= 0)
        return DescribedRoot(out elements);
      ComplexTypeDef first = ByTypeId[0];
      if (first.Type is null)
      {
        if (ValueConverter.IsCollection(reader))
          elements = true; // version 1 does not say which: its elements (the collection paired as an object would leave its nested objects without entries, or with the wrong one if they were paired too)
        return first.Props.Count > 0 ? first : null;
      }
      if (first.IsCollection)
      {
        if (first.Props.Count == 0 || !WrittenAsMap(CollectionInfo.Get(first.Type).Attribute))
          return null; // a collection written as its elements (a type id)
        elements = false;
        return first;
      }
      ComplexTypeDef collection = RootAfterItsElements(first, selection, settings);
      if (collection is null)
        return first;
      elements = false;
      return collection;
    }

    /// <summary>
    /// The root collection written as a map whose entry follows the classes of its elements: a writer resolves the elements before the properties, so a collection written with both gets its entry
    /// after them (without <see cref="MsgPackOptions.CompleteSchemas"/>; complete schemas of versions up to 2026.11.30.1 listed every such collection after them, Schema/SchemaTypes now adds it first).
    /// It is the first entry of a collection written as a map; that is the root's when it is a collection of the first entry's class and no class of the schema holds it (otherwise it is a value below the root).
    /// Null when there is none.
    /// </summary>
    private ComplexTypeDef RootAfterItsElements(ComplexTypeDef first, MemberSelection selection, MsgPackOptions settings)
    {
      for (int t = 1; t < ByTypeId.Count; t++)
      {
        ComplexTypeDef def = ByTypeId[t];
        if (!def.IsCollection || def.Props.Count == 0 || !WrittenAsMap(CollectionInfo.Get(def.Type).Attribute))
          continue;
        Type element = ElementObjectTypeOf(def.Type, settings);
        return element != null && element.IsAssignableFrom(first.Type) && !IsHeld(def.Type, selection, settings) ? def : null;
      }
      return null;
    }

    /// <summary>
    /// A property of a class of the schema, or the elements of a collection of it, holds objects of the type (see <see cref="ObjectTypeOf"/>).
    /// </summary>
    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = TrimReasons.ModelTypes)]
    private bool IsHeld(Type type, MemberSelection selection, MsgPackOptions settings)
    {
      for (int t = 0; t < ByTypeId.Count; t++)
      {
        Type holder = ByTypeId[t].Type;
        if (holder is null)
          continue;
        if (ValueConverter.IsCollection(holder) && ElementObjectTypeOf(holder, settings) == type)
          return true;
        MemberInfo[] members = FullPropertyInfo.GetMembers(holder, selection);
        for (int m = 0; m < members.Length; m++)
          if (ObjectTypeOf(WrittenTypeOf(members[m]), EnumerableAttributeOf(members[m]), settings, out bool _) == type)
            return true;
      }
      return false;
    }

    /// <summary>
    /// The root entry of a schema of version 2 (<see cref="RootEntry"/>).
    /// </summary>
    /// <param name="elements">The root is a collection of objects of the entry, null when not known</param>
    private ComplexTypeDef DescribedRoot(out bool? elements)
    {
      elements = null;
      if (RootEntry >= ByTypeId.Count)
        return null;
      ComplexTypeDef root = ByTypeId[RootEntry];
      if (root.SchemaRaw != null)
        elements = SchemaBytes.HoldsInCollection(root.SchemaRaw, RootTypeOffset, root.SchemaSettings);
      return root;
    }

    /// <summary>
    /// The entry of the objects the content of a writer's collection written as a map holds (<c>{ "@": elements, ...properties }</c>): the one schema version 2 describes, or the entry of the class of its elements.
    /// Null when there is none (a collection written by its properties only, or not a collection).
    /// </summary>
    private ComplexTypeDef ContentOf(ComplexTypeDef def, MsgPackOptions settings)
    {
      if (def.ContentEntry >= 0)
        return def.ContentEntry < ByTypeId.Count ? ByTypeId[def.ContentEntry] : null;
      if (!def.IsCollection)
        return null;
      SerializeEnumerableAttribute attribute = CollectionInfo.Get(def.Type).Attribute;
      if (attribute != null && !attribute.SerializeElements)
        return null;
      Type element = ElementObjectTypeOf(def.Type, settings);
      return element != null && ByType.TryGetValue(element, out ComplexTypeDef content) ? content : null;
    }

    /// <summary>
    /// The entry of the objects the property <paramref name="name"/> of the writer's class of <paramref name="def"/> holds: by the declared type of the writer's property (its class was found),
    /// or by the type a schema of version 2 describes. Null when there is none.
    /// </summary>
    /// <param name="elements">The property holds a collection of objects of the entry; null when not known</param>
    private ComplexTypeDef ValueDef(ComplexTypeDef def, string name, bool ignoreCase, MemberSelection selection, MsgPackOptions settings, out bool? elements)
    {
      elements = null;
      if (def.Type != null)
      {
        MemberInfo writtenProp = MemberNamed(def.Type, name, ignoreCase, selection);
        if (writtenProp is null)
          return null;
        Type writtenValue = ObjectTypeOf(WrittenTypeOf(writtenProp), EnumerableAttributeOf(writtenProp), settings, out bool writesMany);
        elements = writesMany;
        return writtenValue != null && ByType.TryGetValue(writtenValue, out ComplexTypeDef next) ? next : null;
      }
      if (def.ValueEntries is null)
        return null;
      string written = FullPropertyInfo.WrittenNameOf(name, settings);
      int position = written == name ? -1 : PositionOf(def, written, ignoreCase); // PropertyNamingPolicy: the reader's name for it, then its .NET name
      if (position < 0)
        position = PositionOf(def, name, ignoreCase);
      int entry = position < 0 || position >= def.ValueEntries.Length ? -1 : def.ValueEntries[position];
      if (entry < 0 || entry >= ByTypeId.Count)
        return null;
      if (def.TypeOffsets != null && position < def.TypeOffsets.Length)
        elements = SchemaBytes.HoldsInCollection(def.SchemaRaw, def.TypeOffsets[position], def.SchemaSettings);
      return ByTypeId[entry];
    }

    /// <returns>The position of the name in the entry, or with <paramref name="ignoreCase"/> of the one name that equals it ignoring case, -1 when none</returns>
    private static int PositionOf(ComplexTypeDef def, string name, bool ignoreCase)
    {
      if (def.IdByName.TryGetValue(name, out int position))
        return position;
      if (!ignoreCase)
        return -1;
      position = -1;
      for (int t = 0; t < def.Props.Count; t++)
      {
        if (!string.Equals(def.Props[t], name, StringComparison.OrdinalIgnoreCase))
          continue;
        if (position >= 0)
          return -1; // several names (as IdsIgnoringCase)
        position = t;
      }
      return position;
    }

    private bool HasOwnEntry(Type type)
    {
      return ByType.ContainsKey(type) || (_unresolved > 0 && (FindUnresolved(TypeResolver.GetTypeName(type, true)) ?? FindUnresolved(TypeResolver.GetTypeName(type, false))) != null);
    }

    /// <summary>
    /// The candidate (FullPropertyInfo.GetMembers: properties, then fields) with the name, or with <paramref name="ignoreCase"/> the only one whose name equals it ignoring case.
    /// </summary>
    private static MemberInfo MemberNamed(Type type, string name, bool ignoreCase, MemberSelection selection)
    {
      MemberInfo[] props = FullPropertyInfo.GetMembers(type, selection);
      MemberInfo found = null;
      int matches = 0;
      for (int t = 0; t < props.Length; t++)
      {
        if (string.Equals(props[t].Name, name, StringComparison.Ordinal))
          return props[t];
        if (ignoreCase && string.Equals(props[t].Name, name, StringComparison.OrdinalIgnoreCase))
        {
          found = props[t];
          matches++;
        }
      }
      return matches == 1 ? found : null; // as IdsIgnoringCase: none when several names equal it
    }

    /// <summary>
    /// The type a member's value is written as: the surrogate of its own converter ([MsgPackConverter] on the member), otherwise its type.
    /// </summary>
    private static Type WrittenTypeOf(MemberInfo member)
    {
      return FullPropertyInfo.AttributesOf(member).Converter?.SurrogateType ?? FullPropertyInfo.TypeOf(member);
    }

    /// <summary>
    /// The member's own <see cref="SerializeEnumerableAttribute"/> (it decides for the member's value over the one of its type), null for none.
    /// </summary>
    private static SerializeEnumerableAttribute EnumerableAttributeOf(MemberInfo member)
    {
      return FullPropertyInfo.AttributesOf(member).ByName.TryGetValue(nameof(SerializeEnumerableAttribute), out object attribute) ? attribute as SerializeEnumerableAttribute : null;
    }

    /// <summary>
    /// The serializers write a collection as a map when its attribute asks for its properties or leaves its elements out (<c>{ "@": elements, ...properties }</c>, see SerializeCollection):
    /// an object of its own entry, not an array of its elements.
    /// </summary>
    private static bool WrittenAsMap(SerializeEnumerableAttribute attribute)
    {
      return attribute != null && (attribute.SerializeProperties || !attribute.SerializeElements);
    }

    /// <summary>
    /// The class of the objects a value of this type holds: itself, the element type of a collection, the value type of a dictionary, the type of a nullable. Null for values that are not objects (numbers, strings...).
    /// A collection written as a map (<see cref="WrittenAsMap"/>) is an object itself.
    /// </summary>
    /// <param name="own">The attribute of the member the value is in (it decides for the value itself, not for its elements), null for none</param>
    /// <param name="settings">Their converters: a value of a type with one is its surrogate</param>
    /// <param name="elements">The objects are the elements of a collection (or the values of a dictionary), not the value itself</param>
    private static Type ObjectTypeOf(Type type, SerializeEnumerableAttribute own, MsgPackOptions settings, out bool elements)
    {
      elements = false;
      for (int depth = 0; depth <= 8 && type != null; depth++)
      {
        type = Nullable.GetUnderlyingType(type) ?? type;
        Converters.MsgPackConverter converter = settings?.ConverterFor(type);
        if (converter != null)
        {
          type = converter.SurrogateType;
          continue;
        }
        if (type.IsPrimitive || type.IsEnum || type == typeof(string) || type == typeof(decimal) || type == typeof(object) || type.IsPointer || type.ContainsGenericParameters)
          return null;
        if (!ValueConverter.IsCollection(type))
          return type;
        CollectionInfo collection = CollectionInfo.Get(type);
        if (WrittenAsMap(own ?? collection.Attribute))
          return type;
        own = null;
        elements = true;
        type = collection.IsDictionary ? collection.ValueType : collection.ElementType;
      }
      return null;
    }

    /// <summary>
    /// The class of the objects the elements of a collection hold (see <see cref="ObjectTypeOf"/>): of a collection written as a map, its elements (its content).
    /// </summary>
    private static Type ElementObjectTypeOf(Type collection, MsgPackOptions settings)
    {
      CollectionInfo info = CollectionInfo.Get(collection);
      return ObjectTypeOf(info.IsDictionary ? info.ValueType : info.ElementType, null, settings, out bool _);
    }

    /// <summary>
    /// Reading an object (with values) of a class that has no entry: its values are indexes into an entry of the writer's class, but which one is not known.
    /// This throws rather than matching the values by position. When the differences are collected (<see cref="MsgPackOptions._differences"/>), the object is reported, and skipped unless <see cref="MsgPackOptions.ReadErrors"/> is FailFast.
    /// </summary>
    /// <param name="assignedTo">The property the object is assigned to (null for the root and elements)</param>
    /// <returns>True when the object is to be skipped (left null)</returns>
    internal bool SkipIfNoEntry(Type type, MsgPackOptions settings, FullPropertyInfo assignedTo)
    {
      if (!HasNoEntry(type, settings))
        return false;
      Type[] writers = null;
      if (_ambiguous != null)
        _ambiguous.TryGetValue(type, out writers);
      if (settings._differences is null)
        throw NoEntry(type, writers);
      Exception error = NoEntry(type, writers);
      if (settings._differences.UnmatchedClass(type, assignedTo, writers, error))
        return true;
      throw error;
    }

    internal bool HasNoEntry(Type type, MsgPackOptions settings)
    {
      if (TryGetDef(type, out ComplexTypeDef _))
        return false;
      if (FullPropertyInfo.GetStaticallyIncludedProps(type, settings).Length == 0)
        return false; // not an object with properties (e.g. a DateTimeOffset written as an array)
      for (int t = 0; t < settings._propertyNameResolvers.Length; t++)
        if (!(settings._propertyNameResolvers[t] is IndexedSchemaTypeResolver))
          return false; // custom property ids are not indexes into the schema
      return true;
    }

    /// <param name="writers">The writer's classes the class was paired with (more than one, so none was used), null when it was not paired</param>
    private Exception NoEntry(Type type, Type[] writers)
    {
      StringBuilder message = new StringBuilder("The data has no schema entry for ").Append(type.FullName).Append(", so its values cannot be matched to its properties. ");
      if (writers is null)
      {
        message.Append("The data was written with another class (");
        for (int t = 0; t < ByTypeId.Count; t++)
        {
          if (t > 0)
            message.Append(", ");
          message.Append(ByTypeId[t].TypeName);
        }
        message.Append("), and none of them could be paired with ").Append(type.Name)
          .Append(" (the root is the first class of the schema, or the root schema version 2 names, the other classes follow from the properties both classes have: by the types of the writer's classes, or without them by the types schema version 2 describes). ");
      }
      else
      {
        message.Append(type.Name).Append(" is read where the writer had different classes (");
        for (int t = 0; t < writers.Length; t++)
        {
          if (t > 0)
            message.Append(", ");
          message.Append(writers[t].Name);
        }
        message.Append("), so it could not be paired with one of them. ");
      }
      return new MsgPackException(message.Append("Deserialize with an out ReadDifferences to skip such objects and get them reported.").ToString());
    }

    private static Exception UnresolvedType(ComplexTypeDef def, MsgPackOptions settings)
    {
      StringBuilder message = new StringBuilder("Unable to resolve type \"").Append(def.TypeName).Append("\" using resolver(s): ");
      IMsgPackTypeResolver[] resolvers = settings._typeResolvers;
      for (int t = 0; t < resolvers.Length; t++)
      {
        if (t > 0)
          message.Append(", ");
        message.Append(resolvers[t].GetType().Name);
      }
      message.Append("\r\nIt may help to pre-register your type like this:\r\n  MsgPackTypes.CacheAssemblyTypes(typeof(").Append(def.TypeName).Append("));");
      if (!(def.ResolveError is null))
        message.Append("\r\n").Append(def.ResolveError);
      return new UnresolvedTypeException(def.TypeName, message.ToString());
    }

    /// <summary>
    /// Resolve the name (stored in the schema) using the other resolvers (they may have provided the name, see <see cref="ComplexTypeDef"/>) or the default name resolver.
    /// </summary>
    private static Type ResolveTypeName(string typeName, Type assignedTo, MsgPackOptions settings)
    {
      IMsgPackTypeResolver[] resolvers = settings._typeResolvers;
      Dictionary<object, object> noProperties = new Dictionary<object, object>(0);
      for (int t = resolvers.Length - 1; t >= 0; t--)
      {
        if (resolvers[t] is IndexedSchemaTypeResolver)
          continue;

        Type type = resolvers[t].Resolve(typeName, assignedTo, null, noProperties, settings);
        if (type != null && !type.ContainsGenericParameters)
          return type;
      }

      Type found = TypeResolver.ResolveInternal(typeName, assignedTo, resolvers, false);
      return found is null || found.ContainsGenericParameters ? null : found; // a class nested in a generic one (an F# case "GA" of Gen<'T>): resolved where the declared type closes it
    }

    object IMsgPackPropertyIdResolver.GetId(FullPropertyInfo assignedTo, MsgPackOptions settings)
    {
      ComplexTypeDef def;
      if (!TryGetDef(assignedTo.Member.ReflectedType, out def))
      {
        if (assignedTo.AssignedToType is null)
          return null;

        def = GetComplex(assignedTo.Member.ReflectedType, settings); // does not resolve property ids, so no recursion
      }

      object found = IdIn(def, assignedTo.WrittenName);
      if (found is null && assignedTo.WrittenName != assignedTo.Name && def.IdByName.TryGetValue(assignedTo.Name, out int byName)) // PropertyNamingPolicy: the .NET name (a writer without the policy)
        return BoxedId(byName);
      if (found is null && settings._propertyNameCaseInsensitive && IdIgnoringCase(def, assignedTo, settings, out int id))
        return BoxedId(id);
      return found;
    }

    /// <summary>
    /// The id of a property that a property id resolver gave the string id <paramref name="name"/>: the index of that name in the entry (see <see cref="FullPropertyInfo"/>.SchemaName),
    /// null when the entry (of the data) does not have it.
    /// </summary>
    internal object IdOfSchemaName(FullPropertyInfo assignedTo, string name, MsgPackOptions settings)
    {
      ComplexTypeDef def;
      if (!TryGetDef(assignedTo.Member.ReflectedType, out def))
      {
        if (assignedTo.AssignedToType is null)
          return null;
        def = GetComplex(assignedTo.Member.ReflectedType, settings);
      }
      return IdIn(def, name);
    }

    /// <summary>
    /// Writing: the id of a name an object of the type keeps as extension data (see ExtensionDataMember): its position in the type's entry, added after the names the entry has
    /// (as the names of a collection's properties are, see <see cref="IdIn"/>).
    /// </summary>
    internal object IdOfKeptName(Type type, string name, MsgPackOptions settings)
    {
      ComplexTypeDef def = GetComplex(type, settings);
      if (def.IdByName.TryGetValue(name, out int id))
        return BoxedId(id);
      if (IsFrozen)
        throw SchemaGrowthException.Instance;
      return BoxedId(def.AddProp(name));
    }

    private object IdIn(ComplexTypeDef def, string name)
    {
      if (def.IdByName.TryGetValue(name, out int id))
        return BoxedId(id);

      if (def.IsCollection)
      {
        if (IsFrozen)
          throw SchemaGrowthException.Instance;
        return def.AddProp(name);
      }
      return null;
    }

    /// <summary>
    /// <see cref="MsgPackOptions.PropertyNameCaseInsensitive"/>: the position of the name in the entry that equals the property's name ignoring case (see <see cref="ComplexTypeDef.IdsIgnoringCase"/>).
    /// </summary>
    private static bool IdIgnoringCase(ComplexTypeDef def, FullPropertyInfo assignedTo, MsgPackOptions settings, out int id)
    {
      Type reader = assignedTo.Member.ReflectedType;
      ComplexTypeDef.CaseInsensitiveIds known = def.IgnoringCase;
      if (known is null || known.Reader != reader)
      {
        FullPropertyInfo[] props = FullPropertyInfo.GetStaticallyIncludedProps(reader, settings);
        string[] names = new string[props.Length];
        for (int t = 0; t < props.Length; t++)
          names[t] = props[t].WrittenName; // GetId is only asked for the properties without a name of another resolver
        def.IgnoringCase = known = new ComplexTypeDef.CaseInsensitiveIds(reader, def.IdsIgnoringCase(names));
      }
      return known.Ids.TryGetValue(assignedTo.WrittenName, out id);
    }

    private void ResolveDeserializedTypes(MsgPackOptions settings)
    {

      for (int t = 0; t < ByTypeId.Count; t++)
      {
        ComplexTypeDef def = ByTypeId[t];
        if (def.Type is null)
        {
          // Without the declared type (not known yet) a name may not resolve: another assembly, or a short name of several types. That is decided where the entry is used (Resolve, TryGetDef)
          try
          {
            def.Type = ResolveTypeName(def.TypeName, null, settings);
          }
          catch (MsgPackException)
          {
            throw; // e.g. a name that could load an assembly
          }
          catch (Exception ex)
          {
            def.ResolveError = ex.Message;
          }
        }

        if (def.Type is null)
          _unresolved++;
        else if (!ByType.ContainsKey(def.Type))
          ByType.Add(def.Type, def);
      }
    }


    // We know the fixed structure of our schema, so we can omit the oop stuff to keep it small
    public byte[] Pack()
    {
      return Pack(null);
    }

    /// <param name="settings">Settings used for the rest of the data (e.g. to use the same <see cref="MsgPackSettings.EndianAction"/>)</param>
    public byte[] Pack(MsgPackOptions settings)
    {
      ByteWriter bytes = new ByteWriter();
      WriteTo(bytes, settings ?? new DefaultOptions());
      return bytes.ToArray();
    }

    /// <summary>
    /// The schema in the <see cref="MsgPackOptions.SchemaVersion"/> of the settings.
    /// </summary>
    /// <param name="byteOrder">The <see cref="MsgPackSettings.EndianAction"/> of the bytes</param>
    /// <param name="root">The declared type of the root (version 2 describes it)</param>
    /// <param name="settings">The settings the body is written with</param>
    internal byte[] Pack(MsgPackOptions byteOrder, Type root, MsgPackOptions settings)
    {
      if (settings._schemaVersion != SchemaVersion.Described)
        return Pack(byteOrder);
      ByteWriter bytes = new ByteWriter();
      DescribedSchema.Write(bytes, ByTypeId, root, settings, byteOrder);
      return bytes.ToArray();
    }

    /// <summary>
    /// A map of type names with an array of property names, written directly (the same bytes as packing them as MpMap, MpArray and MpString items)
    /// </summary>
    /// <param name="settings">Only the <see cref="MsgPackSettings.EndianAction"/> is used (for the lengths of long names and large schemas)</param>
    private void WriteTo(ByteWriter bytes, MsgPackOptions settings)
    {
      bytes.WriteMapHeader(ByTypeId.Count, settings);
      for (int t = 0; t < ByTypeId.Count; t++)
      {
        ComplexTypeDef def = ByTypeId[t];
        WriteName(bytes, def.TypeName, settings);
        bytes.WriteArrayHeader(def.Props.Count, settings);
        for (int p = 0; p < def.Props.Count; p++)
          WriteName(bytes, def.Props[p], settings);
      }
    }

    private static void WriteName(ByteWriter bytes, string name, MsgPackOptions settings)
    {
      if (name is null)
        bytes.Write((byte)MsgPackTypeId.MpNull);
      else
        bytes.WriteString(name, settings);
    }

    /// <returns>null if the stream starts with nil (null is serialized without a schema)</returns>
    /// <exception cref="MsgPackException">When the stream does not start with a schema</exception>
    public static IndexedSchemaTypeResolver Unpack(System.IO.Stream bytes, MsgPackOptions settings)
    {
      if (settings is null)
        settings = new DefaultOptions();

      int first = bytes.ReadByte();
      if (first < 0)
        throw new MsgPackException("Unexpected end of data.", 0, MsgPackTypeId.NeverUsed);
      if (first == (int)MsgPackTypeId.MpNull)
        return null;
      if (!SchemaBytes.IsMap(first))
        throw SchemaBytes.NotASchema(first);

      return FromBytes(SchemaBytes.ReadRaw(bytes, first, settings), settings, settings);
    }

    /// <summary>
    /// The schema of the given bytes (see <see cref="SchemaBytes.ReadRaw"/>), with the types resolved.
    /// </summary>
    /// <param name="lengthSettings">The <see cref="MsgPackSettings.EndianAction"/> the bytes were read with, null for the byte order of the specification (<see cref="SchemaBytes.Canonical"/>)</param>
    /// <param name="settings">Resolves the types</param>
    internal static IndexedSchemaTypeResolver FromBytes(byte[] raw, MsgPackOptions lengthSettings, MsgPackOptions settings)
    {
      List<ComplexTypeDef> defs = SchemaBytes.Parse(raw, lengthSettings, out SchemaVersion _, out int rootEntry, out int rootTypeOffset);
      IndexedSchemaTypeResolver ret = new IndexedSchemaTypeResolver() { ByTypeId = defs, ByType = new Dictionary<Type, ComplexTypeDef>(defs.Count), RootEntry = rootEntry, RootTypeOffset = rootTypeOffset, _fromData = true };
      ret.ResolveDeserializedTypes(settings);
      return ret;
    }

    /// <summary>
    /// A copy that can be extended (not frozen), the types and properties keep their ids.
    /// </summary>
    internal IndexedSchemaTypeResolver Copy()
    {
      IndexedSchemaTypeResolver copy = new IndexedSchemaTypeResolver()
      {
        ByTypeId = new List<ComplexTypeDef>(ByTypeId.Count),
        ByType = new Dictionary<Type, ComplexTypeDef>(ByType.Count),
        _unresolved = _unresolved,
        _ambiguous = _ambiguous is null ? null : new Dictionary<Type, Type[]>(_ambiguous),
        RootEntry = RootEntry,
        RootTypeOffset = RootTypeOffset,
        _fromData = _fromData
      };

      Dictionary<ComplexTypeDef, ComplexTypeDef> copies = new Dictionary<ComplexTypeDef, ComplexTypeDef>(ByTypeId.Count);
      for (int t = 0; t < ByTypeId.Count; t++)
      {
        ComplexTypeDef def = ByTypeId[t];
        ComplexTypeDef defCopy = new ComplexTypeDef() { Type = def.Type, TypeName = def.TypeName, TypeId = def.TypeId, Props = new List<string>(def.Props), ResolveError = def.ResolveError, ValueEntries = def.ValueEntries, ContentEntry = def.ContentEntry, TypeOffsets = def.TypeOffsets, ContentTypeOffset = def.ContentTypeOffset, SchemaRaw = def.SchemaRaw, SchemaSettings = def.SchemaSettings };
        copy.ByTypeId.Add(defCopy);
        copies.Add(def, defCopy);
      }

      foreach (KeyValuePair<Type, ComplexTypeDef> entry in ByType)
        copy.ByType.Add(entry.Key, copies.TryGetValue(entry.Value, out ComplexTypeDef defCopy) ? defCopy : entry.Value);

      return copy;
    }

    /// <summary>
    /// From now on the schema is only read (by several threads), the lookups that are otherwise built when first used are built now.
    /// </summary>
    internal void Freeze()
    {
      for (int t = 0; t < ByTypeId.Count; t++)
      {
        Dictionary<string, int> built = ByTypeId[t].IdByName;
      }
      IsFrozen = true;
    }
  }

  public class ComplexTypeDef
  {
    public ComplexTypeDef() { }

    public ComplexTypeDef(int id, Type type, MsgPackOptions settings)
    {
      Type = type;
      TypeId = id;

      // Get type name from downstream resolvers

      for (int t = 0; t < settings._typeResolvers.Length; t++)
      {
        IMsgPackTypeResolver resolver = settings._typeResolvers[t];
        if (resolver is IndexedSchemaTypeResolver)
          continue;

        TypeName = resolver.IdForType(type, null, settings) as string;
        if (!string.IsNullOrEmpty(TypeName))
          break;
      }

      if (string.IsNullOrEmpty(TypeName))
        TypeName = TypeResolver.GetTypeName(type, (settings._addTypeIdOptions & AddTypeIdOption.FullName) > 0);
    }

    /// <exception cref="MsgPackException">When property id resolvers give two properties the same name (as FullPropertyInfo checks the ids)</exception>
    internal void ParseProps(FullPropertyInfo[] props, MsgPackOptions settings)
    {
      if (Props.Capacity < Props.Count + props.Length)
        Props.Capacity = Props.Count + props.Length; // one array per entry (every call is a new session)
      bool renamed = false;
      for (int t = 0; t < props.Length; t++)
      {
        string name = FullPropertyInfo.SchemaNameOf(props[t], settings);
        renamed |= props[t].SchemaName != null;
        if (renamed) // the .NET names are unique (see FullPropertyInfo._uniqueName), a resolver's may equal another name
        {
          int other = Props.IndexOf(name);
          if (other >= 0)
            throw new MsgPackException($"The {props[other].Kind} {Type.Name}.{props[other].Name} and the {props[t].Kind} {Type.Name}.{props[t].Name} have the same id \"{name}\", the keys of a map must be unique.");
        }
        Props.Add(name);
      }
      ParsedFrom = props;
    }

    /// <summary>
    /// A schema of version 2 read from the data: per property (the positions of <see cref="Props"/>) the entry of the objects its values hold (-1 for none), null for version 1 or an entry made here.
    /// For readers without the writer's classes (see IndexedSchemaTypeResolver.BindReaderTypes).
    /// </summary>
    internal int[] ValueEntries;

    /// <summary>
    /// A schema of version 2 read from the data: the entry of the objects the content of this entry holds (<c>["@", type]</c>: the elements of a collection), -1 for none.
    /// </summary>
    internal int ContentEntry = -1;

    /// <summary>
    /// A schema of version 2 read from the data: per property (the positions of <see cref="Props"/>) where its type starts in <see cref="SchemaRaw"/> (-1 when not described),
    /// null for version 1 or an entry made here. For the values a reader keeps as extension data (KeptValues.WithoutSchema: the objects in them by names), parsed when needed (<see cref="PropType"/>).
    /// </summary>
    internal int[] TypeOffsets;

    /// <summary>
    /// A schema of version 2 read from the data: where the type of the content starts (<c>["@", type]</c>), -1 for none.
    /// </summary>
    internal int ContentTypeOffset = -1;

    /// <summary>
    /// A schema of version 2 read from the data: its bytes and the settings of their byte order (null for the specification's).
    /// </summary>
    internal byte[] SchemaRaw;
    internal MsgPackOptions SchemaSettings;

    /// <summary>
    /// A schema of version 2: the types are described (<see cref="PropType"/>).
    /// </summary>
    internal bool IsDescribed { get { return TypeOffsets != null; } }

    /// <summary>
    /// The type of the property at the position (an entry index, a kind or <c>[kind, ...]</c>, see SchemaBytes.TypeAt), null when not described.
    /// </summary>
    internal object PropType(int position)
    {
      return TypeOffsets is null || position < 0 || position >= TypeOffsets.Length ? null : SchemaBytes.TypeAt(SchemaRaw, TypeOffsets[position], SchemaSettings);
    }

    /// <summary>
    /// The type of the content (<c>["@", type]</c>), null for none.
    /// </summary>
    internal object ContentType { get { return SchemaBytes.TypeAt(SchemaRaw, ContentTypeOffset, SchemaSettings); } }

    /// <summary>
    /// The properties (of the session) <see cref="Props"/> was made of, null for an entry read from the data or copied: see <see cref="IndexedSchemaTypeResolver.TryAssignIds"/>.
    /// </summary>
    internal FullPropertyInfo[] ParsedFrom;

    /// <summary>
    /// The properties of the reader at the positions of <see cref="Props"/>, kept for the properties they were found for (see ValueConverter.PropertiesByPosition).
    /// <para>One reference, replaced as a whole: a frozen schema is read by several threads.</para>
    /// </summary>
    internal volatile PositionBinding ByPosition;

    internal sealed class PositionBinding
    {
      internal readonly FullPropertyInfo[] Props;
      internal readonly int Count;
      internal readonly FullPropertyInfo[] Properties;

      internal PositionBinding(FullPropertyInfo[] props, int count, FullPropertyInfo[] properties)
      {
        Props = props;
        Count = count;
        Properties = properties;
      }
    }

    /// <summary>
    /// <see cref="MsgPackOptions.PropertyNameCaseInsensitive"/> with the indexed schema: the positions of the names of this entry that a property of the reader has only ignoring case (camelCase writers), by the name of the property.
    /// A property that is not named in the entry gets the one name that equals its name ignoring case, none when several names of the entry or several properties equal each other ignoring case (as keys of maps are matched).
    /// </summary>
    /// <param name="readerNames">The names of the reader's properties</param>
    internal Dictionary<string, int> IdsIgnoringCase(IList<string> readerNames)
    {
      Dictionary<string, int> result = new Dictionary<string, int>(StringComparer.Ordinal);
      Dictionary<string, int> byName = new Dictionary<string, int>(Props.Count, StringComparer.OrdinalIgnoreCase); // the position, -1 for several names
      for (int t = 0; t < Props.Count; t++)
        if (Props[t] != null)
          byName[Props[t]] = byName.ContainsKey(Props[t]) ? -1 : t;

      Dictionary<string, int> readers = new Dictionary<string, int>(readerNames.Count, StringComparer.OrdinalIgnoreCase); // how many properties have the name
      for (int t = 0; t < readerNames.Count; t++)
        readers[readerNames[t]] = readers.TryGetValue(readerNames[t], out int count) ? count + 1 : 1;

      for (int t = 0; t < readerNames.Count; t++)
      {
        string name = readerNames[t];
        if (byName.TryGetValue(name, out int position) && position >= 0 && readers[name] == 1 && !string.Equals(Props[position], name, StringComparison.Ordinal))
          result[name] = position;
      }
      return result;
    }

    /// <summary>
    /// <see cref="IdsIgnoringCase"/> for the properties of the last reader class IndexedSchemaTypeResolver.GetId asked for, replaced as a whole: a frozen schema is read by several threads.
    /// </summary>
    internal volatile CaseInsensitiveIds IgnoringCase;

    internal sealed class CaseInsensitiveIds
    {
      internal readonly Type Reader;
      internal readonly Dictionary<string, int> Ids;

      internal CaseInsensitiveIds(Type reader, Dictionary<string, int> ids)
      {
        Reader = reader;
        Ids = ids;
      }
    }

    internal int AddProp(string name)
    {
      int id = Props.Count;
      IdByName.Add(name, id); // before Props.Add, the getter may build the lookup from Props
      Props.Add(name);
      return id;
    }

    /// <summary>
    /// Collections (except strings) are serialized as their elements, their properties only when asked for.
    /// </summary>
    internal bool IsCollection
    {
      get { return Type != null && Type != typeof(string) && typeof(System.Collections.IEnumerable).IsAssignableFrom(Type); }
    }

    [IgnoreDataMember]
    public Type Type { get; set; } // for runtime only

    [XmlElement("N")]
    public string TypeName { get; set; }

    [IgnoreDataMember]
    public int TypeId { get; set; }

    // used to have PropType as value, but there is no need to preserve more info than the name.
    [XmlElement("P")]
    public List<string> Props { get; set; } = new List<string>();

    /// <summary>
    /// Why the name was not resolved when the schema was read (for the message when it is needed).
    /// </summary>
    internal string ResolveError;


    private Dictionary<string, int> _idByName;
    [IgnoreDataMember]
    public Dictionary<string, int> IdByName
    {
      get
      {
        if (_idByName != null)
          return _idByName;

        _idByName = new Dictionary<string, int>(Props.Count);
        if(Props.Count <= 0)
          return _idByName;

        for (int t = Props.Count - 1; t != 0; t--)
          _idByName.Add(Props[t], t);
        _idByName.Add(Props[0], 0);

        return _idByName;
      }
    }
  }
}
