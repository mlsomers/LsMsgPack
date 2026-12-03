using LsMsgPack;
using LsMsgPackDebug;
using System;
using System.Globalization;
using System.Text;

namespace ObjectDebugger
{
  /// <summary>
  /// A value of the reconstructed object tree: a property, an element of a collection or an entry of a dictionary.
  /// <para>This is a leaf (a primitive value), <see cref="ComplexObject"/> holds the objects and collections.</para>
  /// </summary>
  public class PrimitiveObject
  {
    /// <summary>
    /// The property name, "[index]" for an element of a collection, the key for an entry of a dictionary.
    /// </summary>
    public string Name { get; set; }

    /// <summary>
    /// The .NET type name when the data tells it (a type id or the indexed schema), otherwise null (see <see cref="Kind"/>).
    /// </summary>
    public string Type { get; set; }

    /// <summary>
    /// The <see cref="Type"/> was inferred from the shape of the data (e.g. the length of an array matches the properties of a type in the schema), not read from a type id.
    /// </summary>
    public bool TypeIsGuess { get; set; }

    /// <summary>
    /// The type the writer declared for this value (version 2 of the indexed schema, <c>SchemaVersion.Described</c>), null when the data does not tell it.
    /// </summary>
    public DeclaredType DeclaredType { get; set; }

    /// <summary>
    /// <see cref="DeclaredType"/> as text, with the names of the types of the schema (e.g. "list&lt;Line&gt;", "datetime?").
    /// </summary>
    public string DeclaredTypeText { get; set; }

    /// <summary>
    /// For a nil whose declared type (version 2 of the schema) is a value type, or whose property has <c>[DefaultValue]</c>: the value that was left out, as a reader gets it
    /// (e.g. "0", "false", "NL"). Null otherwise (a nil that is null).
    /// </summary>
    public string DefaultText
    {
      get { return _rare?.DefaultText; }
      set { if (value != null || _rare != null) Rare.DefaultText = value; }
    }

    /// <summary>
    /// The item holding the type id (the value of the key ""), null when the value has none (or the item tree was not kept).
    /// </summary>
    public MsgPackItem TypeIdItemRef
    {
      get { return _rare?.TypeIdItemRef; }
      set { if (value != null || _rare != null) Rare.TypeIdItemRef = value; }
    }

    /// <summary>
    /// What the data holds here (for a leaf).
    /// </summary>
    public ValueKind ValueKind { get; set; }

    /// <summary>
    /// The unpacked value of a leaf: integers have the smallest type that holds them (not the type they were written from), a timestamp a DateTime of the settings' ReadDateTimeKind (UTC by default), an extension without a registered type is the <see cref="MpExt"/> itself.
    /// </summary>
    public object Value { get; set; }

    /// <summary>
    /// The first item of this value, the key when it is an entry of a map. Null when the item tree was not kept (only PreservePackages keeps the items of arrays and maps).
    /// </summary>
    public MsgPackItem FirstItemRef { get; set; }

    /// <summary>
    /// The item holding the value. Null when the item tree was not kept.
    /// </summary>
    public MsgPackItem LastItemRef { get; set; }

    public ComplexObject Parent { get; internal set; }

    /// <summary>
    /// What went wrong reading or interpreting this value (null when nothing did).
    /// </summary>
    public string Error
    {
      get { return _rare?.Error; }
      set { if (value != null || _rare != null) Rare.Error = value; }
    }

    /// <summary>
    /// A <see cref="ValueKind.Reference"/> (ReferenceHandling.Preserve): the object or value it points to (the explorers link to it), null when the path leads to no value before it.
    /// </summary>
    public PrimitiveObject ReferenceTarget
    {
      get { return _rare?.ReferenceTarget; }
      set { if (value != null || _rare != null) Rare.ReferenceTarget = value; }
    }

    /// <summary>
    /// A place for the user interface to refer to its own element (e.g. the tree node).
    /// </summary>
    public object Tag
    {
      get { return _rare?.Tag; }
      set { if (value != null || _rare != null) Rare.Tag = value; }
    }

    /// <summary>
    /// The properties only some values have: there is a member per value of the data, these fields in the member itself would make it a third larger.
    /// </summary>
    private sealed class RareProperties
    {
      public string DefaultText;
      public MsgPackItem TypeIdItemRef;
      public string Error;
      public PrimitiveObject ReferenceTarget;
      public object Tag;
    }

    private RareProperties _rare;

    private RareProperties Rare
    {
      get { return _rare ?? (_rare = new RareProperties()); }
    }

    /// <summary>
    /// Names from the root, like a C# expression (e.g. "Lines[2].Product"), empty for the root.
    /// </summary>
    public string Path
    {
      get
      {
        if (Parent is null)
          return string.Empty;
        string parentPath = Parent.Path;
        if (Name != null && Name.StartsWith("[", StringComparison.Ordinal))
          return parentPath + Name;
        return string.IsNullOrEmpty(parentPath) ? Name : string.Concat(parentPath, ".", Name);
      }
    }

    public void AddError(string message)
    {
      Error = Error is null ? message : string.Concat(Error, Environment.NewLine, message);
    }

    /// <summary>
    /// The value as text, for displaying it.
    /// </summary>
    public virtual string ValueText
    {
      get
      {
        // The bytes that were kept are not the value (a str has its ends in its value)
        if (LastItemRef is MsgPackVarLen varLen && varLen.IsTruncated && !(LastItemRef is MpString))
          return LastItemRef.ToString();
        if (ValueKind == ValueKind.Reference && ReferenceTarget != null)
          return string.Concat("reference to ", ReferenceTarget.Parent is null ? "the root" : ReferenceTarget.Path);
        return FormatValue(Value);
      }
    }

    /// <summary>
    /// The type name when known, otherwise what the data holds (e.g. "int").
    /// </summary>
    public virtual string TypeText
    {
      get
      {
        if (Type != null)
          return Type;
        if (Value is MpExt ext)
          return string.Concat("ext ", ext.TypeSpecifier.ToString(CultureInfo.InvariantCulture));
        if (ValueKind == ValueKind.Timestamp && LastItemRef is MpDateTime date && date.IsNative)
          return "DateTime"; // LsMsgPack's extension type 6, with its Kind (a timestamp is a moment in UTC)
        return KindName(ValueKind);
      }
    }

    public override string ToString()
    {
      return string.Concat(Name, " = ", ValueText);
    }

    internal static string KindName(ValueKind kind)
    {
      switch (kind)
      {
        case ValueKind.Nil: return "nil";
        case ValueKind.Bool: return "bool";
        case ValueKind.Int: return "int";
        case ValueKind.Float: return "float";
        case ValueKind.String: return "string";
        case ValueKind.Bin: return "bin";
        case ValueKind.Timestamp: return "timestamp";
        case ValueKind.Decimal: return "decimal";
        case ValueKind.Extension: return "ext";
        case ValueKind.Array: return "array";
        case ValueKind.Map: return "map";
        case ValueKind.Error: return "error";
        case ValueKind.Reference: return "reference";
        default: return "custom extension";
      }
    }

    public static string FormatValue(object value)
    {
      if (value is null)
        return "null";
      if (value is string text)
        return text;
      if (value is byte[] bytes)
        return FormatBytes(bytes);
      if (value is MpReference reference)
        return reference.ToString();
      if (value is MpExt ext)
        return string.Concat("ext ", ext.TypeSpecifier.ToString(CultureInfo.InvariantCulture), ": ", FormatBytes((byte[])ext.Value));
      if (value is DateTime time)
        return time.ToString("o", CultureInfo.InvariantCulture);
      if (value is IFormattable formattable)
        return formattable.ToString(null, CultureInfo.InvariantCulture);
      return value.ToString();
    }

    private static string FormatBytes(byte[] bytes)
    {
      const int max = 64;
      StringBuilder sb = new StringBuilder(bytes.Length * 3 + 16);
      for (int t = 0; t < bytes.Length && t < max; t++)
      {
        if (t > 0)
          sb.Append(' ');
        sb.Append(bytes[t].ToString("X2", CultureInfo.InvariantCulture));
      }
      if (bytes.Length > max)
        sb.Append(" ...");
      sb.Append(" (").Append(bytes.Length.ToString(CultureInfo.InvariantCulture)).Append(" bytes)");
      return sb.ToString();
    }
  }
}
