using LsMsgPack.CodeAnalysis;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Threading;

namespace LsMsgPack.Analyzers
{
  /// <summary>
  /// The properties and fields of the serialized types (<see cref="ModelTypes"/>): default values that are lost (LSMP001-003, LSMP006) and places where the data picks the type (LSMP004),
  /// the calls and actions that read into such a place (LSMP005) or into a place without property names (LSMP007), classes of other projects that are not checked (LSMP008),
  /// JSON document types (LSMP009), public fields the serializers leave out (LSMP010) and extension data members the serializers refuse (LSMP011); on any member, an enum format that has no effect (LSMP012). See docs/Analyzers.md.
  /// <para>Reported from symbol and operation actions (not at the end of the compilation), so the IDE shows them while typing and offers the code fixes.</para>
  /// </summary>
  [DiagnosticAnalyzer(LanguageNames.CSharp)]
  public sealed class ModelAnalyzer : DiagnosticAnalyzer
  {
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
      ImmutableArray.Create(Rules.MissingDefaultValue, Rules.DefaultValueDiffers, Rules.DefaultValueType, Rules.OpenProperty, Rules.OpenRead,
        Rules.NullReadAsInitial, Rules.UntypedRead, Rules.UncheckedModel, Rules.JsonDocument, Rules.FieldLeftOut, Rules.InvalidExtensionData,
        Rules.EnumFormatWithoutEnum);

    public override void Initialize(AnalysisContext context)
    {
      context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
      context.EnableConcurrentExecution();
      context.RegisterCompilationStartAction(start =>
      {
        INamedTypeSymbol enumFormat = start.Compilation.GetTypeByMetadataName("LsMsgPack.MsgPackEnumFormatAttribute");
        if (enumFormat != null) // any member with the attribute, serialized or not: it has no effect on one that is no enum (and Core alone has the attribute)
          start.RegisterSymbolAction(c => AnalyzeEnumFormat(c, enumFormat), SymbolKind.Property, SymbolKind.Field);
        KnownSymbols known = new KnownSymbols(start.Compilation);
        if (known.IsEmpty && !ModelTypes.AllTypes(start.Compilation, start.Options))
          return; // neither serializer is referenced, and the project of models does not ask for its classes to be checked
        int fields = Fields.ModeOf(start.Compilation, start.Options);
        Models models = new Models(start.Compilation, known, start.Options, fields);
        OtherAssemblies others = new OtherAssemblies(start.Compilation, start.Options);
        start.RegisterSymbolAction(c => AnalyzeProperty(c, known, models, others), SymbolKind.Property);
        start.RegisterSymbolAction(c => AnalyzeField(c, known, models, others, fields), SymbolKind.Field);
        start.RegisterSymbolAction(c => AnalyzeBaseType(c, models, others), SymbolKind.NamedType);
        start.RegisterSymbolAction(c => AnalyzeExtensionData(c, models), SymbolKind.NamedType);
        start.RegisterSymbolAction(c => AnalyzeAction(c, known, others), SymbolKind.Method);
        start.RegisterOperationAction(c => AnalyzeCall(c, known, others), OperationKind.Invocation, OperationKind.ObjectCreation);
        if (known.MinimalApiBody != null)
          start.RegisterSyntaxNodeAction(c => AnalyzeMinimalApiType(c, known, others), SyntaxKind.GenericName);
      });
    }

    /// <summary>
    /// <see cref="ModelTypes"/> of the compilation, found when the first property is analyzed (a cancelled search is not kept).
    /// </summary>
    private sealed class Models
    {
      private readonly Compilation _compilation;
      private readonly KnownSymbols _known;
      private readonly AnalyzerOptions _options;
      private readonly int _fields;
      private readonly object _lock = new object();
      private volatile ModelTypes _types;

      public Models(Compilation compilation, KnownSymbols known, AnalyzerOptions options, int fields)
      {
        _compilation = compilation;
        _known = known;
        _options = options;
        _fields = fields;
      }

      public ModelTypes Get(CancellationToken cancellation)
      {
        ModelTypes types = _types;
        if (types != null)
          return types;
        lock (_lock)
        {
          if (_types is null)
            _types = ModelTypes.Find(_compilation, _known, _options, _fields, cancellation);
          return _types;
        }
      }
    }

    #region Properties and fields

    /// <summary>
    /// LSMP011: the extension data members of a serialized class (ExtensionDataMembers.Candidates, as Core's ExtensionDataMember finds them): reported where the class declares one,
    /// when it is marked but of a type the runtime can't fill, or when the class (with its base classes) has more than one. A class that only inherits them is not reported again.
    /// </summary>
    private static void AnalyzeExtensionData(SymbolAnalysisContext context, Models models)
    {
      INamedTypeSymbol type = (INamedTypeSymbol)context.Symbol;
      if (type.TypeKind != TypeKind.Class && type.TypeKind != TypeKind.Struct)
        return;
      List<ISymbol> candidates = ExtensionDataMembers.Candidates(type);
      if (candidates.Count == 0)
        return;
      bool declaresOne = false;
      for (int t = 0; t < candidates.Count; t++)
        declaresOne |= SymbolEqualityComparer.Default.Equals(candidates[t].ContainingType, type);
      if (!declaresOne || !models.Get(context.CancellationToken).Contains(type))
        return;

      for (int t = 0; t < candidates.Count; t++)
      {
        ISymbol member = candidates[t];
        if (!SymbolEqualityComparer.Default.Equals(member.ContainingType, type) || member.Locations.Length == 0)
          continue;
        ITypeSymbol memberType = ExtensionDataMembers.TypeOf(member);
        if (!ExtensionDataMembers.IsValidType(memberType, context.Compilation))
          context.ReportDiagnostic(Diagnostic.Create(Rules.InvalidExtensionData, member.Locations[0], string.Concat(type.Name, ".", member.Name),
            string.Concat("is marked as extension data but is a ", memberType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat), ", which the serializers can't fill (a MsgPackExtensionData, or a dictionary of string to object)"), type.Name));
        else if (t > 0) // the first one found is the one the runtime would take, the others are too many
          context.ReportDiagnostic(Diagnostic.Create(Rules.InvalidExtensionData, member.Locations[0], string.Concat(type.Name, ".", member.Name),
            string.Concat("keeps extension data, and so does '", candidates[0].ContainingType.Name, ".", candidates[0].Name, "': a class has one such member"), type.Name));
        else if (candidates.Count > 1)
          context.ReportDiagnostic(Diagnostic.Create(Rules.InvalidExtensionData, member.Locations[0], string.Concat(type.Name, ".", member.Name),
            string.Concat("keeps extension data, and so does '", candidates[1].ContainingType.Name, ".", candidates[1].Name, "': a class has one such member"), type.Name));
      }
    }

    /// <summary>
    /// LSMP012: <c>[MsgPackEnumFormat]</c> on a property or field whose type is no enum nor a nullable enum, where the runtime ignores it (Core's <c>PropertyAttributeSet.EnumType</c>:
    /// the member's own value only, not collection elements). A type parameter may be an enum when it is closed, it is not reported.
    /// </summary>
    private static void AnalyzeEnumFormat(SymbolAnalysisContext context, INamedTypeSymbol attributeType)
    {
      ISymbol member = context.Symbol;
      if (member.IsImplicitlyDeclared) // the backing field of an auto-property: the runtime reads the property's attributes
        return;
      AttributeData attribute = null;
      ImmutableArray<AttributeData> attributes = member.GetAttributes();
      for (int t = 0; t < attributes.Length; t++)
      {
        if (SymbolEqualityComparer.Default.Equals(attributes[t].AttributeClass, attributeType))
        {
          attribute = attributes[t];
          break;
        }
      }
      if (attribute is null)
        return;
      ITypeSymbol type = member is IPropertySymbol property ? property.Type : ((IFieldSymbol)member).Type;
      ITypeSymbol value = type is INamedTypeSymbol named && named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T ? named.TypeArguments[0] : type;
      if (value.TypeKind == TypeKind.Enum || value.TypeKind == TypeKind.TypeParameter || value.TypeKind == TypeKind.Error)
        return;
      Location location = attribute.ApplicationSyntaxReference?.GetSyntax(context.CancellationToken).GetLocation() ?? member.Locations[0];
      context.ReportDiagnostic(Diagnostic.Create(Rules.EnumFormatWithoutEnum, location, string.Concat(member.ContainingType.Name, ".", member.Name), Display(type)));
    }

    private static void AnalyzeProperty(SymbolAnalysisContext context, KnownSymbols known, Models models, OtherAssemblies others)
    {
      IPropertySymbol property = (IPropertySymbol)context.Symbol;
      if (property.IsStatic || property.IsIndexer || property.DeclaredAccessibility != Accessibility.Public || property.GetMethod is null || property.IsImplicitlyDeclared
        || (property.SetMethod != null && property.SetMethod.DeclaredAccessibility != Accessibility.Public))
        return; // what FilterNonSettable and FilterStatic leave out
      ModelTypes types = models.Get(context.CancellationToken);
      if (!types.Contains(property.ContainingType) || IsIgnored(property) || ExtensionDataMembers.IsExtensionMember(property))
        return;
      AnalyzeMember(context, property, property.Type, property.SetMethod != null, known, others, types);
    }

    /// <summary>
    /// A field the serializers write (with the mode of the project, <see cref="Fields.ModeOf"/>) is checked as a property: a readonly one as a property without a setter.
    /// A public field they leave out with the default mode is LSMP010.
    /// </summary>
    private static void AnalyzeField(SymbolAnalysisContext context, KnownSymbols known, Models models, OtherAssemblies others, int mode)
    {
      IFieldSymbol field = (IFieldSymbol)context.Symbol;
      ModelTypes types = models.Get(context.CancellationToken);
      if (!MemberRules.IsFieldOfState(field) || !types.Contains(field.ContainingType) || IsIgnored(field) || ExtensionDataMembers.IsExtensionMember(field))
        return;
      if (MemberRules.IsFieldCandidate(field, mode))
      {
        AnalyzeMember(context, field, field.Type, !field.IsReadOnly, known, others, types);
        return;
      }
      if (mode == MemberRules.FieldsAttributed && field.DeclaredAccessibility == Accessibility.Public && !Fields.MarksItsMembers(field.ContainingType) && WouldRoundTrip(field))
        context.ReportDiagnostic(Diagnostic.Create(Rules.FieldLeftOut, field.Locations[0], string.Concat(field.ContainingType.Name, ".", field.Name)));
    }

    /// <summary>
    /// Serialized, the field would be written and read back (LSMP010 is not reported where opting in changes nothing or makes writing throw): a mutable field not of a type that is never written
    /// (Type, MemberInfo, delegates) nor a JSON document type; a readonly one only when a reader fills it (a collection) or the constructor it calls takes it (FilterNonSettable, ObjectConstructor).
    /// </summary>
    private static bool WouldRoundTrip(IFieldSymbol field)
    {
      if (MemberRules.IsNeverWritten(field.Type) || JsonPart(field.Type) != null)
        return false;
      if (!field.IsReadOnly || Fields.IsFillable(field.Type))
        return true;
      IMethodSymbol withValues = ValuesConstructor.Of(field.ContainingType);
      return withValues != null && ValuesConstructor.Takes(withValues, field);
    }

    /// <summary>
    /// The rules for a property or field the serializers write.
    /// </summary>
    /// <param name="settable">Set from the data (a public setter, a field that is not readonly); otherwise written only (GetOnlyProperties), and only LSMP009 applies</param>
    private static void AnalyzeMember(SymbolAnalysisContext context, ISymbol member, ITypeSymbol type, bool settable, KnownSymbols known, OtherAssemblies others, ModelTypes types)
    {
      string name = string.Concat(member.ContainingType.Name, ".", member.Name);
      Location location = member.Locations[0];
      ITypeSymbol written = MemberRules.HasMemberConverter(member, type, out ITypeSymbol surrogate) ? surrogate : type; // a member's own converter writes the surrogate: the type rules are about it (none for binary data)
      written = types.AsWritten(written); // and the options' converters write theirs, also of elements and type arguments
      ITypeSymbol json = written is null ? null : JsonPart(written);
      if (json != null)
        context.ReportDiagnostic(Diagnostic.Create(Rules.JsonDocument, location, string.Concat("'", name, "' is declared as ", Display(type)), Display(json)));
      if (!settable)
        return; // without a setter (GetOnlyProperties) or readonly: written, but never set from the data
      ITypeSymbol open = written is null ? null : OpenPart(written);
      if (open != null)
        context.ReportDiagnostic(Diagnostic.Create(Rules.OpenProperty, location, name, Display(type), Display(open)));
      INamedTypeSymbol other = written is null ? null : others.FindUnchecked(written);
      if (other != null)
        context.ReportDiagnostic(Diagnostic.Create(Rules.UncheckedModel, location, Display(other), other.ContainingAssembly.Name));

      CheckDefaults(context, member, type, name, known);
    }

    /// <summary>
    /// A serialized class deriving from a class of another assembly that no analyzer checked (LSMP008): the properties of the base class are written too.
    /// </summary>
    private static void AnalyzeBaseType(SymbolAnalysisContext context, Models models, OtherAssemblies others)
    {
      INamedTypeSymbol type = (INamedTypeSymbol)context.Symbol;
      if (type.TypeKind != TypeKind.Class || type.BaseType is null || type.IsImplicitlyDeclared || !models.Get(context.CancellationToken).Contains(type))
        return;
      INamedTypeSymbol other = others.FindUnchecked(type.BaseType);
      if (other != null)
        context.ReportDiagnostic(Diagnostic.Create(Rules.UncheckedModel, type.Locations[0], Display(other), other.ContainingAssembly.Name));
    }

    /// <summary>
    /// The "ignore" attributes FilterIgnoredAttribute recognizes (by full name, as it does; [NonSerialized] on fields).
    /// </summary>
    internal static bool IsIgnored(ISymbol member)
    {
      foreach (AttributeData attribute in member.GetAttributes())
      {
        switch (attribute.AttributeClass?.ToDisplayString())
        {
          case "System.NonSerializedAttribute":
          case "System.Xml.Serialization.XmlIgnoreAttribute":
          case "Newtonsoft.Json.JsonIgnoreAttribute":
          case "System.Runtime.Serialization.IgnoreDataMemberAttribute":
          case "MessagePack.IgnoreMemberAttribute":
            return true;
          case "System.Text.Json.Serialization.JsonIgnoreAttribute":
            if (!HasNamedArgument(attribute, "Condition", out TypedConstant condition) || Equals(condition.Value, 1)) // JsonIgnoreCondition.Always
              return true;
            break;
          case "PolyType.PropertyShapeAttribute":
            if (HasNamedArgument(attribute, "Ignore", out TypedConstant ignore) && Equals(ignore.Value, true))
              return true;
            break;
        }
      }
      return false;
    }

    private static bool HasNamedArgument(AttributeData attribute, string name, out TypedConstant value)
    {
      foreach (KeyValuePair<string, TypedConstant> argument in attribute.NamedArguments)
      {
        if (argument.Key == name)
        {
          value = argument.Value;
          return true;
        }
      }
      value = default(TypedConstant);
      return false;
    }

    #endregion

    #region Defaults

    /// <param name="member">A property or field</param>
    private static void CheckDefaults(SymbolAnalysisContext context, ISymbol member, ITypeSymbol type, string name, KnownSymbols known)
    {
      IMethodSymbol withValues = ValuesConstructor.Of(member.ContainingType);
      if (withValues is null && !IsConstructed(member.ContainingType))
        return; // created without a constructor (ObjectCreation.ConstructorOrUninitialized): a left out property keeps the type's default, as the writer assumes
      if (withValues != null && ValuesConstructor.Takes(withValues, member))
        return; // the constructor gets the value the writer leaves out
      Compilation compilation = context.Compilation;
      ITypeSymbol underlying = UnderlyingType(type);
      InitialValue initial = InitialValue.Find(member, compilation, context.CancellationToken, withValues);
      Location location = member.Locations[0];
      // int A = 1, B = 2: the attributes are the declaration's, so a fix of the attribute would change the other fields too
      bool sharedAttributes = member is IFieldSymbol && member.DeclaringSyntaxReferences.Length == 1
        && member.DeclaringSyntaxReferences[0].GetSyntax(context.CancellationToken).Parent is VariableDeclarationSyntax declaration && declaration.Variables.Count > 1;

      AttributeData defaultValue = null;
      foreach (AttributeData attribute in member.GetAttributes())
        if (SerializerUses.Same(attribute.AttributeClass, known.DefaultValueAttribute))
          defaultValue = attribute;

      if (defaultValue is null)
      {
        if (initial.IsConstant && !IsDefault(initial.Value, type) && !(initial.Value is string text && text.Length == 0))
        {
          string argument = Literal(initial.Value, underlying, initial.Expression, initial.Model, location);
          context.ReportDiagnostic(Diagnostic.Create(Rules.MissingDefaultValue, location, Properties(sharedAttributes ? null : argument, null), name, argument, DefaultText(type)));
        }
        return;
      }

      if (!(defaultValue.ApplicationSyntaxReference?.GetSyntax(context.CancellationToken) is AttributeSyntax attributeSyntax))
        return;
      Location at = attributeSyntax.GetLocation();
      ImmutableArray<TypedConstant> arguments = defaultValue.ConstructorArguments;
      if (arguments.Length == 2) // (Type, string): converted by the TypeConverter of the type when the attribute is read
      {
        ITypeSymbol of = arguments[0].Value as ITypeSymbol;
        if (of != null && !SameType(of, underlying) && type.SpecialType != SpecialType.System_Object)
        {
          context.ReportDiagnostic(Diagnostic.Create(Rules.DefaultValueType, at, NoFix, name, attributeSyntax.ArgumentList?.Arguments.ToString(), Display(type)));
          return;
        }
        if (underlying.SpecialType == SpecialType.System_Decimal && arguments[1].Value is string decimalText && initial.IsConstant
          && decimal.TryParse(decimalText, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal parsed))
        {
          if (!Equals(parsed, initial.Value))
          {
            string argument = Literal(initial.Value, underlying, initial.Expression, initial.Model, location);
            context.ReportDiagnostic(Diagnostic.Create(Rules.DefaultValueDiffers, at, Properties(sharedAttributes ? null : argument, null), name, attributeSyntax.ArgumentList?.Arguments.ToString(), argument));
          }
          else if (IsNullable(type))
            ReportNullReadAsInitial(context, name, initial, underlying, location);
        }
        else if (!initial.Found && arguments[1].Value is string text && text.Length > 0)
          context.ReportDiagnostic(Diagnostic.Create(Rules.DefaultValueDiffers, at, NoFix, name, attributeSyntax.ArgumentList?.Arguments.ToString(), DefaultText(type))); // nothing sets it
        return;
      }
      if (arguments.Length != 1 || arguments[0].Kind == TypedConstantKind.Array || arguments[0].IsNull || type.SpecialType == SpecialType.System_Object)
        return; // [DefaultValue(null)] is never left out (FilterDefaultValues ignores it)

      TypedConstant value = arguments[0];
      string written = attributeSyntax.ArgumentList.Arguments[0].ToString();
      if (!SameType(value.Type, underlying))
      {
        string converted = Convert(value.Value, underlying, out object convertedValue) ? Literal(convertedValue, underlying, null, null, location) : null;
        context.ReportDiagnostic(Diagnostic.Create(Rules.DefaultValueType, at, Properties(sharedAttributes ? null : converted, null), name, string.Concat(written, " (", Display(value.Type), ")"), Display(type)));
        return;
      }

      if (initial.IsConstant)
      {
        if (!Equals(initial.Value, value.Value))
        {
          string argument = Literal(initial.Value, underlying, initial.Expression, initial.Model, location);
          string initializer = initial.CanReplace ? written : null;
          context.ReportDiagnostic(Diagnostic.Create(Rules.DefaultValueDiffers, at, Properties(sharedAttributes ? null : argument, initializer), name, written, argument));
        }
        else if (IsNullable(type))
          ReportNullReadAsInitial(context, name, initial, underlying, location);
      }
      else if (!initial.Found && !IsDefault(value.Value, type))
      {
        // Nothing sets it: a reader gives the left out value the type's default
        string initializer = initial.CanAdd ? written : null;
        context.ReportDiagnostic(Diagnostic.Create(Rules.DefaultValueDiffers, at, Properties(null, initializer), name, written, DefaultText(type)));
      }
    }

    /// <summary>
    /// LSMP006: [DefaultValue] equals the initial value, so the writer keeps null, but as nil in the array layout, which a reader takes as left out (ExplicitNullKeepsTheConstructorValue).
    /// </summary>
    private static void ReportNullReadAsInitial(SymbolAnalysisContext context, string name, InitialValue initial, ITypeSymbol underlying, Location location)
    {
      string value = Literal(initial.Value, underlying, initial.Expression, initial.Model, location);
      context.ReportDiagnostic(Diagnostic.Create(Rules.NullReadAsInitial, location, name, value));
    }

    /// <summary>
    /// The property can hold null: a reference type or a nullable value type.
    /// </summary>
    private static bool IsNullable(ITypeSymbol type)
    {
      return !type.IsValueType || !SameType(UnderlyingType(type), type);
    }

    private static readonly ImmutableDictionary<string, string> NoFix = ImmutableDictionary<string, string>.Empty;

    private static ImmutableDictionary<string, string> Properties(string argument, string initializer)
    {
      ImmutableDictionary<string, string> properties = NoFix;
      if (argument != null)
        properties = properties.Add(Rules.ArgumentKey, argument);
      if (initializer != null)
        properties = properties.Add(Rules.InitializerKey, initializer);
      return properties;
    }

    /// <summary>
    /// A reader creates the objects with a constructor (and so runs the initializers): a class with a parameterless constructor (of any accessibility, also the implicit one), a struct with an explicit one.
    /// </summary>
    private static bool IsConstructed(INamedTypeSymbol type)
    {
      if (type.IsAbstract)
        return true; // the classes deriving from it run its initializers
      foreach (IMethodSymbol constructor in type.InstanceConstructors)
        if (constructor.Parameters.Length == 0 && (type.TypeKind == TypeKind.Class || !constructor.IsImplicitlyDeclared))
          return true;
      return false;
    }

    private static ITypeSymbol UnderlyingType(ITypeSymbol type)
    {
      if (type is INamedTypeSymbol named && named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
        return named.TypeArguments[0];
      return type;
    }

    private static bool SameType(ITypeSymbol a, ITypeSymbol b)
    {
      return SymbolEqualityComparer.Default.Equals(a, b);
    }

    /// <summary>
    /// What FilterDefaultValues leaves out without [DefaultValue]: null (references and nullables), zero, false, '\0'.
    /// </summary>
    private static bool IsDefault(object value, ITypeSymbol type)
    {
      if (value is null)
        return true;
      if (!type.IsValueType || !SameType(UnderlyingType(type), type))
        return false; // a nullable is only left out when it is null
      switch (value)
      {
        case bool b: return !b;
        case char c: return c == '\0';
        case string _: return false;
        case float f: return f == 0;
        case double d: return d == 0;
        case decimal m: return m == 0;
        case IConvertible number: return System.Convert.ToDecimal(number, CultureInfo.InvariantCulture) == 0;
        default: return false;
      }
    }

    private static string DefaultText(ITypeSymbol type)
    {
      if (!type.IsValueType || !SameType(UnderlyingType(type), type))
        return "null";
      switch (type.SpecialType)
      {
        case SpecialType.System_Boolean: return "false";
        case SpecialType.System_Char: return "'\\0'";
        default: return "0";
      }
    }

    /// <summary>
    /// The value as a constant of the type (for the code fix of LSMP003: [DefaultValue(1)] on a long becomes [DefaultValue(1L)]).
    /// </summary>
    private static bool Convert(object value, ITypeSymbol type, out object converted)
    {
      converted = null;
      Type target;
      switch (type.TypeKind == TypeKind.Enum ? ((INamedTypeSymbol)type).EnumUnderlyingType.SpecialType : type.SpecialType)
      {
        case SpecialType.System_SByte: target = typeof(sbyte); break;
        case SpecialType.System_Byte: target = typeof(byte); break;
        case SpecialType.System_Int16: target = typeof(short); break;
        case SpecialType.System_UInt16: target = typeof(ushort); break;
        case SpecialType.System_Int32: target = typeof(int); break;
        case SpecialType.System_UInt32: target = typeof(uint); break;
        case SpecialType.System_Int64: target = typeof(long); break;
        case SpecialType.System_UInt64: target = typeof(ulong); break;
        case SpecialType.System_Single: target = typeof(float); break;
        case SpecialType.System_Double: target = typeof(double); break;
        case SpecialType.System_Decimal: target = typeof(decimal); break;
        default: return false;
      }
      if (!(value is IConvertible) || value is string || value is bool || value is char)
        return false;
      try
      {
        converted = System.Convert.ChangeType(value, target, CultureInfo.InvariantCulture);
        return Equals(System.Convert.ChangeType(converted, value.GetType(), CultureInfo.InvariantCulture), value); // no precision lost
      }
      catch (Exception ex) when (ex is OverflowException || ex is InvalidCastException || ex is FormatException)
      {
        return false;
      }
    }

    /// <summary>
    /// The argument of [DefaultValue] for the value: the initializer as it is written when it has the property's type, otherwise a literal of that type
    /// (decimal as <c>typeof(decimal), "1.5"</c>: an attribute cannot take a decimal).
    /// </summary>
    private static string Literal(object value, ITypeSymbol type, ExpressionSyntax written, SemanticModel model, Location location)
    {
      if (written != null && model != null && type.SpecialType != SpecialType.System_Decimal && SameType(model.GetTypeInfo(written).Type, type))
        return written.ToString();

      if (type.TypeKind == TypeKind.Enum)
      {
        foreach (ISymbol member in type.GetMembers())
          if (member is IFieldSymbol field && field.HasConstantValue && Equals(field.ConstantValue, value))
            return string.Concat(Display(type), ".", field.Name);
        return string.Concat("(", Display(type), ")", System.Convert.ToString(value, CultureInfo.InvariantCulture));
      }

      switch (value)
      {
        case string s: return SyntaxFactory.Literal(s).Text;
        case char c: return SyntaxFactory.Literal(c).Text;
        case bool b: return b ? "true" : "false";
        case int i: return SyntaxFactory.Literal(i).Text;
        case long l: return SyntaxFactory.Literal(l).Text;
        case uint u: return SyntaxFactory.Literal(u).Text;
        case ulong ul: return SyntaxFactory.Literal(ul).Text;
        case float f: return SyntaxFactory.Literal(f).Text;
        case double d: return SyntaxFactory.Literal(d).Text;
        case decimal m: return string.Concat("typeof(decimal), \"", m.ToString(CultureInfo.InvariantCulture), "\"");
        case byte _:
        case sbyte _:
        case short _:
        case ushort _:
          return string.Concat("(", Display(type), ")", System.Convert.ToString(value, CultureInfo.InvariantCulture));
        default: return System.Convert.ToString(value, CultureInfo.InvariantCulture);
      }
    }

    #endregion

    #region Reading into any type

    /// <summary>
    /// <c>Deserialize&lt;object&gt;</c>, <c>ReadAsAsync&lt;List&lt;object&gt;&gt;</c>, <c>Ok(value)</c>, <c>new ObjectContent&lt;T&gt;</c>...
    /// </summary>
    private static void AnalyzeCall(OperationAnalysisContext context, KnownSymbols known, OtherAssemblies others)
    {
      List<SerializedUse> uses = new List<SerializedUse>(1);
      SerializerUses.FromOperation(context.Operation, known, uses);
      Report(context.ReportDiagnostic, uses, others);
    }

    /// <summary>
    /// <c>MsgPackBody&lt;object&gt;</c>, <c>MsgPackResult&lt;T&gt;</c> where a minimal API names them.
    /// </summary>
    private static void AnalyzeMinimalApiType(SyntaxNodeAnalysisContext context, KnownSymbols known, OtherAssemblies others)
    {
      GenericNameSyntax name = (GenericNameSyntax)context.Node;
      if (!SerializerUses.IsMinimalApiTypeName(name))
        return;
      List<SerializedUse> uses = new List<SerializedUse>(1);
      SerializerUses.FromTypeName(name, context.SemanticModel, known, uses, context.CancellationToken);
      Report(context.ReportDiagnostic, uses, others);
    }

    /// <summary>
    /// The result and parameters of a controller action, with a reference to the web formatter of its framework.
    /// </summary>
    private static void AnalyzeAction(SymbolAnalysisContext context, KnownSymbols known, OtherAssemblies others)
    {
      IMethodSymbol method = (IMethodSymbol)context.Symbol;
      if (!SerializerUses.IsController(method.ContainingType, known))
        return;
      List<SerializedUse> uses = new List<SerializedUse>();
      SerializerUses.FromAction(method, known, uses);
      Report(context.ReportDiagnostic, uses, others);
    }

    private static void Report(Action<Diagnostic> report, List<SerializedUse> uses, OtherAssemblies others)
    {
      for (int t = 0; t < uses.Count; t++)
      {
        SerializedUse use = uses[t];
        if (use.Location is null || !use.Location.IsInSource)
          continue;
        INamedTypeSymbol other = others.FindUnchecked(use.Type);
        if (other != null)
          report(Diagnostic.Create(Rules.UncheckedModel, use.Location, Display(other), other.ContainingAssembly.Name));
        ITypeSymbol json = JsonPart(use.Type);
        if (json != null)
          report(Diagnostic.Create(Rules.JsonDocument, use.Location, string.Concat(use.What, use.Reads ? " reads " : " writes ", Display(use.Type)), Display(json)));
        if (!use.Reads)
          continue;
        ITypeSymbol open = OpenPart(use.Type);
        if (open != null)
          report(Diagnostic.Create(Rules.OpenRead, use.Location, use.What, Display(use.Type), Display(open)));
        string untyped = WithoutNames(use.Type);
        if (untyped != null)
          report(Diagnostic.Create(Rules.UntypedRead, use.Location, use.What, Display(use.Type), untyped));
      }
    }

    /// <summary>
    /// What a read into an untyped place makes of an object written as an array of its values (LSMP007): object, or a dictionary with string keys and values of any type. Null for other types.
    /// </summary>
    private static string WithoutNames(ITypeSymbol type)
    {
      if (type.SpecialType == SpecialType.System_Object || type.TypeKind == TypeKind.Dynamic)
        return "as an object[] of its values";
      if (!(type is INamedTypeSymbol named))
        return null;
      if (IsUntypedDictionary(named))
        return "and a dictionary cannot be filled from it (MsgPackException)";
      foreach (INamedTypeSymbol i in named.AllInterfaces)
        if (IsUntypedDictionary(i))
          return "and a dictionary cannot be filled from it (MsgPackException)";
      return null;
    }

    private static bool IsUntypedDictionary(INamedTypeSymbol type)
    {
      if (type.TypeArguments.Length != 2 || type.TypeArguments[0].SpecialType != SpecialType.System_String)
        return false;
      ITypeSymbol value = type.TypeArguments[1];
      if (value.SpecialType != SpecialType.System_Object && value.TypeKind != TypeKind.Dynamic)
        return false;
      string name = type.OriginalDefinition.ToDisplayString();
      return name == "System.Collections.Generic.IDictionary<TKey, TValue>" || name == "System.Collections.Generic.IReadOnlyDictionary<TKey, TValue>";
    }

    /// <summary>
    /// The part of a declared type where the data picks the type a reader creates: object (or dynamic), an interface or abstract class of the framework (IDisposable, Stream...),
    /// a collection of the framework without an element type (ArrayList, Hashtable), also as the element or generic argument of the type. Null when there is none.
    /// <para>The framework's interfaces and abstract classes are implemented by types that run code when they are created or filled, the project's own ones only by the project's (and its dependencies') classes.</para>
    /// </summary>
    internal static ITypeSymbol OpenPart(ITypeSymbol type)
    {
      return OpenPart(type, 0);
    }

    private static ITypeSymbol OpenPart(ITypeSymbol type, int depth)
    {
      if (type is null || depth > 16)
        return null;
      if (type.SpecialType == SpecialType.System_Object || type.TypeKind == TypeKind.Dynamic)
        return type;
      if (type is IArrayTypeSymbol array)
        return OpenPart(array.ElementType, depth + 1);
      if (!(type is INamedTypeSymbol named) || named.TypeKind == TypeKind.Error || named.TypeKind == TypeKind.TypeParameter)
        return null;

      if (named.IsGenericType)
      {
        foreach (ITypeSymbol argument in named.TypeArguments)
        {
          ITypeSymbol open = OpenPart(argument, depth + 1);
          if (open != null)
            return open;
        }
        return null;
      }

      if (ModelTypes.IsInSource(named) || !IsFramework(named))
        return null;
      if (named.TypeKind == TypeKind.Interface || (named.TypeKind == TypeKind.Class && named.IsAbstract))
        return IsRefusedAnyway(named) ? null : named;
      return IsUntypedCollection(named) ? named : null;
    }

    internal static bool IsFramework(INamedTypeSymbol type)
    {
      INamespaceSymbol ns = type.ContainingNamespace;
      while (ns != null && !ns.IsGlobalNamespace && !ns.ContainingNamespace.IsGlobalNamespace)
        ns = ns.ContainingNamespace;
      return ns != null && (ns.Name == "System" || ns.Name == "Microsoft");
    }

    /// <summary>
    /// The serializers refuse Type and MemberInfo whatever the data says, and JSON document types (JsonNode, LSMP009).
    /// </summary>
    private static bool IsRefusedAnyway(INamedTypeSymbol type)
    {
      string name = type.ToDisplayString();
      return name == "System.Type" || name.StartsWith("System.Reflection.", StringComparison.Ordinal) || IsJsonDocument(type);
    }

    /// <summary>
    /// A collection without an element type (its elements are object), e.g. ArrayList, Hashtable, Queue.
    /// </summary>
    private static bool IsUntypedCollection(INamedTypeSymbol type)
    {
      if (type.SpecialType == SpecialType.System_String)
        return false;
      bool enumerable = false;
      foreach (INamedTypeSymbol i in type.AllInterfaces)
      {
        if (i.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T)
          return false;
        enumerable |= i.SpecialType == SpecialType.System_Collections_IEnumerable;
      }
      switch (type.ToDisplayString())
      {
        case "System.Collections.BitArray":
        case "System.Collections.Specialized.StringCollection":
        case "System.Collections.Specialized.StringDictionary":
        case "System.Collections.Specialized.NameValueCollection":
          return false; // their elements have a type
      }
      return enumerable;
    }

    #endregion

    #region JSON document types

    /// <summary>
    /// The JSON document type in a declared type (LSMP009), also as the element or generic argument of the type: System.Text.Json's JsonElement, JsonDocument and JsonNode,
    /// Json.NET's JToken, and the classes deriving from them. Null when there is none.
    /// <para>System.Text.Json's are framework types without settable state (refused by SerializationRules.ThrowIfUnsupportedFrameworkType),
    /// Json.NET's are written as their own properties (Type, Parent, First...) and read back empty or with an exception.</para>
    /// </summary>
    internal static ITypeSymbol JsonPart(ITypeSymbol type)
    {
      return JsonPart(type, 0);
    }

    private static ITypeSymbol JsonPart(ITypeSymbol type, int depth)
    {
      if (type is null || depth > 16)
        return null;
      if (type is IArrayTypeSymbol array)
        return JsonPart(array.ElementType, depth + 1);
      if (!(type is INamedTypeSymbol named) || named.TypeKind == TypeKind.Error)
        return null;
      if (IsJsonDocument(named))
        return named;
      foreach (ITypeSymbol argument in named.TypeArguments)
      {
        ITypeSymbol json = JsonPart(argument, depth + 1);
        if (json != null)
          return json;
      }
      return null;
    }

    private static bool IsJsonDocument(INamedTypeSymbol type)
    {
      for (INamedTypeSymbol b = type; b != null; b = b.BaseType)
      {
        switch (b.ToDisplayString())
        {
          case "System.Text.Json.JsonElement":
          case "System.Text.Json.JsonDocument":
          case "System.Text.Json.Nodes.JsonNode":
          case "Newtonsoft.Json.Linq.JToken":
            return true;
        }
      }
      return false;
    }

    #endregion

    private static string Display(ITypeSymbol type)
    {
      return type.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat);
    }
  }
}
