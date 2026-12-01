using LsMsgPack.CodeAnalysis;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using System.Collections.Generic;

namespace LsMsgPack.Analyzers
{
  /// <summary>
  /// The fields the serializers write: which ones is <see cref="MemberRules"/> (the generator's file, linked: MemberRules.IsFieldCandidate, OptsIn, the mode constants), this is what only the analyzers need.
  /// <para>The runtime takes the mode from the static filters (FilterNonSettable's SerializedFields), which the analyzers cannot see: they read the MSBuild property <c>LsMsgPackFields</c>
  /// (declared in buildTransitive/LsMsgPack.Core.props) and <c>[assembly: LsMsgPackGenerate(Fields = ...)]</c> (wins, as for the generator). <see cref="MemberRules.FieldsAttributed"/> by default.</para>
  /// </summary>
  internal static class Fields
  {
    /// <summary>
    /// The mode the project says the runtime uses: <c>[assembly: LsMsgPackGenerate(Fields = ...)]</c>, otherwise the MSBuild property <c>LsMsgPackFields</c>, otherwise <see cref="MemberRules.FieldsAttributed"/>.
    /// </summary>
    public static int ModeOf(Compilation compilation, AnalyzerOptions options)
    {
      int mode = MemberRules.FieldsAttributed;
      if (options.AnalyzerConfigOptionsProvider.GlobalOptions.TryGetValue("build_property.LsMsgPackFields", out string text) && !string.IsNullOrWhiteSpace(text))
        mode = MemberRules.ParseFields(text, mode);
      foreach (AttributeData attribute in compilation.Assembly.GetAttributes())
      {
        if (attribute.AttributeClass?.ToDisplayString() != "LsMsgPack.LsMsgPackGenerateAttribute")
          continue;
        foreach (KeyValuePair<string, TypedConstant> argument in attribute.NamedArguments)
          if (argument.Key == "Fields" && argument.Value.Value is int value && value >= MemberRules.FieldsNone && value <= MemberRules.FieldsAll)
            mode = value;
      }
      return mode;
    }

    /// <summary>
    /// The type declares its members for serializers that only write the members marked for them (<c>[DataContract]</c>, MessagePack-CSharp's <c>[MessagePackObject]</c> with keys,
    /// not with <c>keyAsPropertyName: true</c>, which writes every public member): a public field without such a mark is left out on purpose.
    /// </summary>
    public static bool MarksItsMembers(INamedTypeSymbol type)
    {
      foreach (AttributeData attribute in type.GetAttributes())
      {
        switch (attribute.AttributeClass?.ToDisplayString())
        {
          case "System.Runtime.Serialization.DataContractAttribute":
            return true;
          case "MessagePack.MessagePackObjectAttribute":
            if (!(attribute.ConstructorArguments.Length > 0 && attribute.ConstructorArguments[0].Value is bool byName && byName))
              return true;
            break;
        }
      }
      return false;
    }

    /// <summary>
    /// GetOnlyCollection.IsFillable: a reader fills the collection a readonly field (or a property without a setter) holds: an IList, IDictionary or ICollection&lt;T&gt;, not an array or string.
    /// </summary>
    public static bool IsFillable(ITypeSymbol type)
    {
      if (type.TypeKind == TypeKind.Array || type.SpecialType == SpecialType.System_String)
        return false;
      if (IsFillableInterface(type))
        return true;
      foreach (INamedTypeSymbol i in type.AllInterfaces)
        if (IsFillableInterface(i))
          return true;
      return false;
    }

    private static bool IsFillableInterface(ITypeSymbol type)
    {
      if (type.TypeKind != TypeKind.Interface)
        return false;
      if (type.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_ICollection_T)
        return true;
      string name = type.ToDisplayString();
      return name == "System.Collections.IList" || name == "System.Collections.IDictionary";
    }
  }
}
