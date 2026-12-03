using LsMsgPack.Converters;
using LsMsgPack.Meta;
using LsMsgPack.TypeResolving.Attributes;
using LsMsgPack.TypeResolving.Filters;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;

namespace LsMsgPack
{
  /// <summary>
  /// The classes a value of a root type can hold, in a fixed order: the entries of a complete schema (<see cref="MsgPackOptions.CompleteSchemas"/>).
  /// <para>Depth first from the root (the class of the root first): a class gets an entry when it has properties (the statically included ones, in <see cref="PropertyOrder"/>)
  /// or when a value of it gets a type id (a class deriving from the declared one), a collection written by its properties (<see cref="SerializeEnumerableAttribute.SerializeProperties"/>, of its type or of the property holding it) when it has some,
  /// before the classes of its elements (a writer adds it after them, once its properties are written: here a root collection is the first entry). The types of its properties, the elements of collections (unless their attribute leaves them out),
  /// the keys and values of dictionaries, pairs, tuples and nullables are followed,
  /// and after a class or interface that is not sealed, the classes deriving from it in the assemblies the root reaches (by full name: the order does not depend on the metadata), also after a collection.</para>
  /// <para>The same types and settings give the same list in any process, so the same schema id. Also used by the TypeScript generator, which writes the schemas the server will write.</para>
  /// <para>Objects with anonymous types below another one are written by names, without an entry (see SerializationRules.WritesByNames): the walk follows them without adding them.</para>
  /// </summary>
  internal sealed class SchemaTypes
  {
    private readonly MsgPackOptions _settings;
    private readonly List<Type> _entries = new List<Type>();
    private readonly HashSet<Type> _withEntry = new HashSet<Type>();
    private readonly HashSet<Type> _visited = new HashSet<Type>();
    private readonly HashSet<Type> _visitedByNames = new HashSet<Type>(); // below an object with an anonymous type
    private readonly HashSet<Type> _propsVisited = new HashSet<Type>(); // collections written by their properties: the properties are followed apart from the elements
    private readonly HashSet<Type> _propsVisitedByNames = new HashSet<Type>();
    private readonly HashSet<Type> _byProperties = new HashSet<Type>();
    private readonly HashSet<Tuple<Type, SerializeEnumerableAttribute, bool>> _derivedVisited = new HashSet<Tuple<Type, SerializeEnumerableAttribute, bool>>(); // collections: per attribute (a value of a derived class keeps the property's)
    private readonly List<Assembly> _assemblies = new List<Assembly>();
    private readonly Dictionary<Type, List<Type>> _derived = new Dictionary<Type, List<Type>>();
    private List<Type> _candidates;

    private SchemaTypes(MsgPackOptions settings)
    {
      _settings = settings;
    }

    /// <summary>
    /// The classes of the entries of the complete schema of <paramref name="root"/>, in the order of their type ids.
    /// </summary>
    /// <param name="settings">The settings of the session (its static filters and property order decide which properties are followed)</param>
    /// <param name="byProperties">The collections among them that are written by their properties (their entries list them, the entries of the other collections only name them for a type id)</param>
    internal static List<Type> Of(Type root, MsgPackOptions settings, out HashSet<Type> byProperties)
    {
      SchemaTypes walk = new SchemaTypes(settings);
      walk.FindAssemblies(root);
      walk.Visit(root, null, false, 0, false);
      byProperties = walk._byProperties;
      return walk._entries;
    }

    /// <param name="assignedTo">The property holding the value (its <see cref="SerializeEnumerableAttribute"/> takes precedence over the collection type's, also for a value of a derived collection), null for the root, elements and the classes deriving from an object's class</param>
    /// <param name="byNames">Below an object with an anonymous type (see SerializationRules.EntersByNames)</param>
    private void Visit(Type type, FullPropertyInfo assignedTo, bool hasTypeId, int depth, bool byNames)
    {
      if (type is null || type.IsGenericParameter || type.ContainsGenericParameters || type.IsPointer || type.IsByRef || depth > _settings._maxDepth)
        return;
      type = Nullable.GetUnderlyingType(type) ?? type;
      MsgPackConverter converter = _settings.ConverterFor(type);
      if (converter != null) // written as its surrogate: an entry only where a type id names it (without properties, see IndexedSchemaTypeResolver.GetComplex)
      {
        if (hasTypeId && _withEntry.Add(type))
          _entries.Add(type);
        if (!Visited(type, byNames))
          return;
        Visit(converter.SurrogateType, null, false, depth + 1, byNames);
        if (!type.IsSealed && !type.IsValueType && !TypeResolver.IsFrameworkAssembly(type.Assembly)) // the classes deriving from it are written as objects, with a type id (a converter is for one exact type)
        {
          List<Type> derived = Derived(type);
          for (int t = 0; t < derived.Count; t++)
            Visit(derived[t], null, true, depth + 1, byNames);
        }
        return;
      }
      if (type.IsArray)
      {
        Visit(type.GetElementType(), null, false, depth + 1, byNames);
        return;
      }
      if (type.IsPrimitive || type.IsEnum || type == typeof(string) || type == typeof(object) || type == typeof(decimal))
        return;
      if (FrameworkTypeInfo.IsKeyValuePair(type) || FrameworkTypeInfo.IsTuple(type))
      {
        if (Visited(type, byNames))
          VisitAll(type.GetGenericArguments(), depth, byNames);
        return;
      }
      if (_settings.HasCustomExtension(type) || FrameworkTypeInfo.GetPlainForm(type) != PlainForm.None)
        return;
      if (typeof(IEnumerable).IsAssignableFrom(type))
      {
        VisitCollection(type, assignedTo, hasTypeId, depth, byNames);
        return;
      }
      if (!DescribedSchema.IsObject(type, _settings))
        return;

      bool concrete = !type.IsAbstract && !type.IsInterface;
      FullPropertyInfo[] props = concrete ? FullPropertyInfo.GetStaticallyIncludedProps(type, _settings) : null;
      bool anonymous = SerializationRules.HasAnonymousType(type);
      if (concrete && (hasTypeId || props.Length > 0) && !(byNames && anonymous) && _withEntry.Add(type))
        _entries.Add(type);
      if (!Visited(type, byNames))
        return;

      if (concrete)
        VisitProps(props, depth, byNames || anonymous);

      if (!type.IsSealed && !type.IsValueType && !TypeResolver.IsFrameworkAssembly(type.Assembly))
      {
        List<Type> derived = Derived(type);
        for (int t = 0; t < derived.Count; t++)
          Visit(derived[t], null, true, depth + 1, byNames);
      }
    }

    /// <summary>
    /// A collection: its entry first when it is written by its properties (<c>{ "@": elements, ...properties }</c>, see the serializers' SerializeCollection) or gets a type id
    /// (<c>{ "": typeId, "@": elements }</c>), then its elements (the keys and values of a dictionary) unless its attribute leaves them out, its properties,
    /// and when it is not sealed the collections deriving from it (with a type id, in the format the property holding it asks for).
    /// </summary>
    private void VisitCollection(Type type, FullPropertyInfo assignedTo, bool hasTypeId, int depth, bool byNames)
    {
      CollectionInfo info = CollectionInfo.Get(type);
      SerializeEnumerableAttribute attribute = SerializationRules.GetEnumerableAttribute(info, assignedTo);
      bool concrete = !type.IsAbstract && !type.IsInterface;
      FullPropertyInfo[] props = null;
      if (concrete && attribute != null && attribute.SerializeProperties)
      {
        props = FullPropertyInfo.GetStaticallyIncludedProps(type, _settings);
        if (props.Length > 0)
          _byProperties.Add(type);
      }
      if (concrete && (hasTypeId || (props != null && props.Length > 0)) && _withEntry.Add(type)) // as the writer's entry: added when its type id or its properties are written (a collection is never written by names)
        _entries.Add(type);

      if ((attribute is null || attribute.SerializeElements) && Visited(type, byNames))
      {
        if (info.IsDictionary || !(info.PairKey is null))
        {
          Visit(info.PairKey?.PropertyType ?? info.KeyType, null, false, depth + 1, byNames);
          Visit(info.PairValue?.PropertyType ?? info.ValueType, null, false, depth + 1, byNames);
        }
        else
          Visit(info.ElementType, null, false, depth + 1, byNames);
      }

      if (props != null && (byNames ? _propsVisitedByNames : _propsVisited).Add(type)) // apart from the elements: a property may write them where another leaves them out, or the other way around
        VisitProps(props, depth, byNames);

      if (!type.IsSealed && !TypeResolver.IsFrameworkAssembly(type.Assembly) && _derivedVisited.Add(Tuple.Create(type, attribute, byNames)))
      {
        List<Type> derived = Derived(type);
        for (int t = 0; t < derived.Count; t++)
          Visit(derived[t], assignedTo, true, depth + 1, byNames);
      }
    }

    private void VisitProps(FullPropertyInfo[] props, int depth, bool byNames)
    {
      for (int t = 0; t < props.Length; t++)
      {
        MsgPackConverter member = props[t].MemberConverter;
        if (member != null) // its value is written as the surrogate, a value of a class deriving from its type as an object
          VisitMemberConverted(props[t].DeclaredType, member, depth + 1, byNames);
        else
          Visit(props[t].DeclaredType, props[t], false, depth + 1, byNames);
      }
    }

    /// <summary>
    /// A member with its own converter: the surrogate, and the classes deriving from the member's type (written as objects with a type id). The member's type itself is not visited
    /// (marking it visited would leave it out where it is written as itself).
    /// </summary>
    private void VisitMemberConverted(Type type, MsgPackConverter converter, int depth, bool byNames)
    {
      Visit(converter.SurrogateType, null, false, depth, byNames);
      type = Nullable.GetUnderlyingType(type) ?? type;
      if (!type.IsSealed && !type.IsValueType && !TypeResolver.IsFrameworkAssembly(type.Assembly))
      {
        List<Type> derived = Derived(type);
        for (int t = 0; t < derived.Count; t++)
          Visit(derived[t], null, true, depth, byNames);
      }
    }

    private void VisitAll(Type[] types, int depth, bool byNames)
    {
      for (int t = 0; t < types.Length; t++)
        Visit(types[t], null, false, depth + 1, byNames);
    }

    /// <returns>False when the type was visited already (in the same context: below an object with an anonymous type its objects with anonymous types get no entries)</returns>
    private bool Visited(Type type, bool byNames)
    {
      return (byNames ? _visitedByNames : _visited).Add(type);
    }

    /// <summary>
    /// The classes of the reached assemblies that derive from (or implement) the type, by full name.
    /// </summary>
    private List<Type> Derived(Type type)
    {
      if (_derived.TryGetValue(type, out List<Type> derived))
        return derived;
      if (_candidates is null)
        _candidates = Candidates();
      derived = new List<Type>();
      for (int t = 0; t < _candidates.Count; t++)
        if (_candidates[t] != type && type.IsAssignableFrom(_candidates[t]))
          derived.Add(_candidates[t]);
      _derived.Add(type, derived);
      return derived;
    }

    /// <summary>
    /// The classes and structs of the reached assemblies that a type id can name, by full name.
    /// </summary>
    private List<Type> Candidates()
    {
      List<Type> candidates = new List<Type>();
      for (int a = 0; a < _assemblies.Count; a++)
      {
        Type[] types = TypesOf(_assemblies[a]);
        for (int t = 0; t < types.Length; t++)
        {
          Type type = types[t];
          if (type is null || type.IsAbstract || type.IsInterface || type.ContainsGenericParameters || type.FullName is null || type.Name.IndexOf('<') >= 0)
            continue; // also compiler generated classes
          candidates.Add(type);
        }
      }
      candidates.Sort((x, y) => string.CompareOrdinal(x.FullName, y.FullName));
      return candidates;
    }

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = TrimReasons.TypeNames)]
    private static Type[] TypesOf(Assembly assembly)
    {
      try
      {
        return assembly.GetTypes();
      }
      catch (ReflectionTypeLoadException ex) // e.g. classes that need an assembly this process does not have: the others still count
      {
        return ex.Types;
      }
    }

    /// <summary>
    /// The assemblies (not the framework's) of the types the root reaches through generic arguments, element types, base types and the types of public properties, as TypeResolver.CacheReachableAssemblies
    /// (and of the non-public properties and the fields the settings serialize).
    /// </summary>
    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = TrimReasons.ModelTypes)]
    private void FindAssemblies(Type root)
    {
      HashSet<Type> visited = new HashSet<Type>();
      Stack<Type> todo = new Stack<Type>();
      MemberSelection selection = FullPropertyInfo.SelectionOf(_settings);
      List<MemberInfo> fields = new List<MemberInfo>();
      todo.Push(root);
      while (todo.Count > 0)
      {
        Type type = todo.Pop();
        if (type is null || type.IsGenericParameter || !visited.Add(type))
          continue;

        if (type.IsArray || type.IsPointer || type.IsByRef)
        {
          todo.Push(type.GetElementType());
          continue;
        }
        Type[] args = type.GenericTypeArguments;
        for (int t = args.Length - 1; t >= 0; t--)
          todo.Push(args[t]);

        if (TypeResolver.IsFrameworkAssembly(type.Assembly))
          continue;

        if (!_assemblies.Contains(type.Assembly))
          _assemblies.Add(type.Assembly);
        todo.Push(type.BaseType);
        PropertyInfo[] props = type.GetProperties(BindingFlags.Instance | BindingFlags.Public);
        for (int t = props.Length - 1; t >= 0; t--)
          todo.Push(props[t].PropertyType);
        List<PropertyInfo> nonPublicProps = FullPropertyInfo.NonPublicCandidates(type, selection.NonPublic);
        for (int t = nonPublicProps.Count - 1; t >= 0; t--)
          todo.Push(nonPublicProps[t].PropertyType);
        fields.Clear();
        FullPropertyInfo.AddFieldCandidates(type, selection.Fields, fields);
        for (int t = fields.Count - 1; t >= 0; t--)
          todo.Push(((FieldInfo)fields[t]).FieldType);
      }
    }
  }
}
