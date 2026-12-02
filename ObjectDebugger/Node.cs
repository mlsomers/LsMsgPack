using LsMsgPack;
using LsMsgPackDebug;
using System;
using System.Collections.Generic;

namespace ObjectDebugger
{
  /// <summary>
  /// The kind of a value in the MsgPack data (what the data tells, not the .NET type it was written from).
  /// </summary>
  public enum ValueKind
  {
    Nil,
    Bool,
    Int,
    Float,
    String,
    Bin,
    Timestamp,
    Decimal,
    Extension,
    /// <summary>A value of another registered custom extension</summary>
    Other,
    Array,
    Map,
    /// <summary>The data could not be read here (an MpError, read on after it with ContinueProcessingOnBreakingError)</summary>
    Error,
    /// <summary>A reference to an earlier value (ReferenceHandling.Preserve, extension type 5: an <see cref="MpReference"/>, the path to that value)</summary>
    Reference
  }

  /// <summary>
  /// One value of the data, read from the item tree where it was kept (PreservePackages), otherwise from the unpacked values (no items, so no offsets).
  /// </summary>
  internal sealed class Node
  {
    /// <summary>
    /// The <see cref="Error"/> of a value holding a value with an error.
    /// </summary>
    public const string NestedError = "A nested item contains an error.";

    /// <summary>
    /// Set when the node is made, it decides what <see cref="_content"/> holds.
    /// </summary>
    public ValueKind Kind;

    /// <summary>
    /// The <see cref="Value"/> of a leaf, the <see cref="Elements"/> of an array or the <see cref="Entries"/> of a map: one field for the three
    /// (a node per value of the data, alive during the whole reconstruction).
    /// </summary>
    private object _content;

    /// <summary>
    /// The value of a leaf (an <see cref="MpExt"/> for an extension without a registered type), null for an array or map.
    /// </summary>
    public object Value
    {
      get { return IsContainer ? null : _content; }
      set { _content = value; }
    }

    /// <summary>
    /// Null when only the unpacked values were kept.
    /// </summary>
    public MsgPackItem Item;

    /// <summary>
    /// The elements of an array, null for other kinds.
    /// </summary>
    public Node[] Elements
    {
      get { return Kind == ValueKind.Array ? (Node[])_content : null; }
      set { _content = value; }
    }

    /// <summary>
    /// The entries of a map, null for other kinds.
    /// </summary>
    public KeyValuePair<Node, Node>[] Entries
    {
      get { return Kind == ValueKind.Map ? (KeyValuePair<Node, Node>[])_content : null; }
      set { _content = value; }
    }

    /// <summary>
    /// What only some nodes have.
    /// </summary>
    private sealed class Rare
    {
      public Node Target;
      public string Error;
    }

    private Rare _rare;

    /// <summary>
    /// A <see cref="ValueKind.Reference"/>: the value it points to (<see cref="LinkReferences"/>), null when the path leads to no value before it.
    /// </summary>
    public Node Target
    {
      get { return _rare?.Target; }
      set
      {
        if (value != null || _rare != null)
          (_rare ?? (_rare = new Rare())).Target = value;
      }
    }

    /// <summary>
    /// Why the data could not be read here (ContinueProcessingOnBreakingError reads on after an error).
    /// </summary>
    public string Error
    {
      get { return _rare?.Error; }
      set
      {
        if (value != null || _rare != null)
          (_rare ?? (_rare = new Rare())).Error = value;
      }
    }

    /// <summary>
    /// A slot of an array or map that an error cut off: the header claims it, the data was not read (the item keeps the slots the data could fill).
    /// </summary>
    public bool Unread;

    /// <summary>
    /// A reference points to this value (<see cref="LinkReferences"/>): the reconstruction keeps the object made of it.
    /// </summary>
    public bool IsTarget;

    public bool IsContainer
    {
      get { return Kind == ValueKind.Array || Kind == ValueKind.Map; }
    }

    /// <summary>
    /// The elements or entries that were read: without the <see cref="Unread"/> slots at the end.
    /// </summary>
    public int ReadCount
    {
      get
      {
        int count = Count;
        if (Kind == ValueKind.Array)
          while (count > 0 && Elements[count - 1].Unread)
            count--;
        else if (Kind == ValueKind.Map)
          while (count > 0 && Entries[count - 1].Key.Unread)
            count--;
        return count;
      }
    }

    public int Count
    {
      get
      {
        if (Kind == ValueKind.Array)
          return Elements.Length;
        if (Kind == ValueKind.Map)
          return Entries.Length;
        return 0;
      }
    }

    public static Node FromItem(MsgPackItem item)
    {
      if (item is null)
        return new Node() { Kind = ValueKind.Nil };

      if (item is MpError error)
      {
        // The partial item is what could be read up to the error
        Node partial = error.PartialItem is null ? new Node() { Kind = ValueKind.Error, Item = item } : FromItem(error.PartialItem);
        // Around a partial item the error only says that it holds one (shown where it is): its own message (how to find the error with the
        // item classes) was repeated on every level above an error, 220 KB of text for data nested 300 levels deep
        string message = error.IsInNestedItem ? NestedError : error.ToString();
        partial.Error = partial.Error is null ? message : string.Concat(message, Environment.NewLine, partial.Error);
        return partial;
      }

      if (item is IMpCompressed compressed) // a compressed body (MsgPackOptions.Compression): its decompressed body is the value
        return FromItem(compressed.Body);

      if (item is MpArray array)
      {
        Array values = (Array)array.Value;
        MsgPackItem[] packed = array.PackedValues;
        // Without PreservePackages the slots stay empty; with it the first slot holds an item (the error where the reading stopped, at the latest)
        bool preserved = packed != null && packed.Length > 0 && !(packed[0] is null);
        Node node = new Node() { Kind = ValueKind.Array, Item = item, Elements = new Node[values.Length] };
        for (int t = 0; t < values.Length; t++)
        {
          MsgPackItem packedItem = packed != null && t < packed.Length ? packed[t] : null;
          node.Elements[t] = packedItem is null ? FromValue(values.GetValue(t)) : FromItem(packedItem);
          if (packedItem is null && preserved && t < packed.Length)
            node.Elements[t].Unread = true;
        }
        return node;
      }

      if (item is MpMap map)
      {
        KeyValuePair<object, object>[] values = (KeyValuePair<object, object>[])map.Value;
        KeyValuePair<MsgPackItem, MsgPackItem>[] packed = map.PackedValues;
        bool preserved = packed != null && packed.Length > 0 && !(packed[0].Key is null);
        Node node = new Node() { Kind = ValueKind.Map, Item = item, Entries = new KeyValuePair<Node, Node>[values.Length] };
        for (int t = 0; t < values.Length; t++)
        {
          MsgPackItem packedKey = packed != null && t < packed.Length ? packed[t].Key : null;
          MsgPackItem packedValue = packed != null && t < packed.Length ? packed[t].Value : null;
          node.Entries[t] = new KeyValuePair<Node, Node>(
            packedKey is null ? FromValue(values[t].Key) : FromItem(packedKey),
            packedValue is null ? FromValue(values[t].Value) : FromItem(packedValue));
          if (packedKey is null && preserved && t < packed.Length)
          {
            node.Entries[t].Key.Unread = true;
            node.Entries[t].Value.Unread = true;
          }
        }
        return node;
      }

      if (item is MpRoot root)
      {
        Node node = new Node() { Kind = ValueKind.Array, Item = item, Elements = new Node[root.Count] };
        for (int t = 0; t < root.Count; t++)
          node.Elements[t] = FromItem(root[t]);
        return node;
      }

      if (item is MpReference)
        return new Node() { Kind = ValueKind.Reference, Value = item, Item = item };

      object value = ValueOfItem(item);
      return new Node() { Kind = KindOf(value), Value = value, Item = item };
    }

    /// <summary>
    /// The <see cref="Kind"/> of the node <see cref="FromItem"/> makes of the item, without making the nodes (keep the two equal).
    /// </summary>
    public static ValueKind KindOfItem(MsgPackItem item)
    {
      while (true)
      {
        if (item is null)
          return ValueKind.Nil;
        if (item is MpError error)
        {
          if (error.PartialItem is null)
            return ValueKind.Error;
          item = error.PartialItem;
          continue;
        }
        if (item is IMpCompressed compressed)
        {
          item = compressed.Body;
          continue;
        }
        if (item is MpArray || item is MpRoot)
          return ValueKind.Array;
        if (item is MpMap)
          return ValueKind.Map;
        if (item is MpReference)
          return ValueKind.Reference;
        return KindOf(ValueOfItem(item));
      }
    }

    /// <summary>
    /// The <see cref="Value"/> of the node <see cref="FromItem"/> makes of a leaf: an extension without a registered type keeps its type specifier (as <c>MsgPackItem.UnpackedValue</c>).
    /// </summary>
    public static object ValueOfItem(MsgPackItem item)
    {
      return item.GetType() == typeof(MpExt) ? item : item.Value;
    }

    /// <param name="value">An unpacked value: object[] for arrays, KeyValuePair&lt;object, object&gt;[] for maps</param>
    public static Node FromValue(object value)
    {
      if (value is MsgPackItem item)
        return FromItem(item);

      if (value is object[] values)
      {
        Node node = new Node() { Kind = ValueKind.Array, Elements = new Node[values.Length] };
        for (int t = 0; t < values.Length; t++)
          node.Elements[t] = FromValue(values[t]);
        return node;
      }

      if (value is KeyValuePair<object, object>[] pairs)
      {
        Node node = new Node() { Kind = ValueKind.Map, Entries = new KeyValuePair<Node, Node>[pairs.Length] };
        for (int t = 0; t < pairs.Length; t++)
          node.Entries[t] = new KeyValuePair<Node, Node>(FromValue(pairs[t].Key), FromValue(pairs[t].Value));
        return node;
      }

      return new Node() { Kind = KindOf(value), Value = value };
    }

    private static ValueKind KindOf(object value)
    {
      if (value is null)
        return ValueKind.Nil;
      if (value is MpExt)
        return ValueKind.Extension;
      if (value is bool)
        return ValueKind.Bool;
      if (value is string)
        return ValueKind.String;
      if (value is byte[])
        return ValueKind.Bin;
      if (value is DateTime)
        return ValueKind.Timestamp;
      if (value is decimal)
        return ValueKind.Decimal;
      if (value is float || value is double)
        return ValueKind.Float;
      if (IsInteger(value))
        return ValueKind.Int;
      return ValueKind.Other;
    }

    /// <summary>
    /// Sets the <see cref="Target"/> of every reference below <paramref name="body"/>, the root value of the payload (the paths start there).
    /// </summary>
    public static void LinkReferences(Node body)
    {
      if (body?.Item is null)
        return;
      List<Node> references = null;
      CollectReferences(body, ref references);
      if (references is null)
        return; // most data has none: no dictionary of all containers
      Dictionary<MsgPackItem, Node> byItem = new Dictionary<MsgPackItem, Node>();
      CollectContainers(body, byItem);
      for (int t = 0; t < references.Count; t++)
      {
        MsgPackItem target = ((MpReference)references[t].Item).FindTarget(body.Item);
        if (target != null && byItem.TryGetValue(target, out Node node))
        {
          references[t].Target = node;
          node.IsTarget = true;
        }
      }
    }

    private static void CollectReferences(Node node, ref List<Node> references)
    {
      if (node.Kind == ValueKind.Reference)
      {
        (references ?? (references = new List<Node>())).Add(node);
        return;
      }
      if (!node.IsContainer || node.Item is null)
        return;
      if (node.Kind == ValueKind.Array)
      {
        for (int t = 0; t < node.Elements.Length; t++)
          CollectReferences(node.Elements[t], ref references);
      }
      else
      {
        for (int t = 0; t < node.Entries.Length; t++)
          CollectReferences(node.Entries[t].Value, ref references);
      }
    }

    private static void CollectContainers(Node node, Dictionary<MsgPackItem, Node> byItem)
    {
      if (!node.IsContainer || node.Item is null)
        return;
      byItem[node.Item] = node;
      if (node.Kind == ValueKind.Array)
      {
        for (int t = 0; t < node.Elements.Length; t++)
          CollectContainers(node.Elements[t], byItem);
      }
      else
      {
        for (int t = 0; t < node.Entries.Length; t++)
          CollectContainers(node.Entries[t].Value, byItem);
      }
    }

    public static bool IsInteger(object value)
    {
      return value is sbyte || value is byte || value is short || value is ushort || value is int || value is uint || value is long || value is ulong;
    }

    /// <summary>
    /// The value of an integer leaf (property ids and type ids in the indexed schema).
    /// </summary>
    public bool TryGetIndex(out long index)
    {
      index = 0;
      if (Kind != ValueKind.Int)
        return false;
      if (Value is ulong big)
      {
        if (big > long.MaxValue)
          return false;
        index = (long)big;
        return true;
      }
      index = Convert.ToInt64(Value);
      return true;
    }

    public bool IsString(string text)
    {
      return Kind == ValueKind.String && string.Equals((string)Value, text, StringComparison.Ordinal);
    }
  }
}
