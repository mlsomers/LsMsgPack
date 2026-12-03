using LsMsgPack;
using LsMsgPackDebug;
using System;
using System.Collections.Generic;

namespace ObjectDebugger
{
  /// <summary>
  /// How sure we are that the data was written from objects (so the objects pane shows more than the MsgPack tree).
  /// </summary>
  public enum ObjectConfidence
  {
    /// <summary>No map with text keys: nothing to name</summary>
    None,
    /// <summary>Maps with text keys, which may as well be dictionaries</summary>
    Low,
    /// <summary>A map with names as keys and values of different kinds (a dictionary's values are usually of one kind)</summary>
    Medium,
    /// <summary>Several maps with the same names as keys: records of one type</summary>
    High,
    /// <summary>Written by LsMsgPack or LsMsgPack from objects: an indexed schema (or a reference to one), or a type id</summary>
    Certain
  }

  /// <summary>
  /// Decides whether to show the objects of data that may have no schema (e.g. written in another language), from the shape of the data alone.
  /// </summary>
  public sealed class ObjectAssessment
  {
    private const int MaxNameLength = 64;
    private const int MaxKeysInReason = 4;

    public ObjectConfidence Confidence { get; private set; }

    /// <summary>
    /// Why, for a tooltip (empty for <see cref="ObjectConfidence.None"/>).
    /// </summary>
    public string Reason { get; private set; } = string.Empty;

    private readonly Dictionary<string, int> _keySets = new Dictionary<string, int>(StringComparer.Ordinal);

    private ObjectAssessment()
    {
    }

    /// <param name="item">An <see cref="MpRoot"/> or a single item, as for <see cref="RootObject.Reconstruct(MsgPackItem, SchemaStore)"/></param>
    public static ObjectAssessment Assess(MsgPackItem item)
    {
      ObjectAssessment assessment = new ObjectAssessment();
      if (item is null)
        return assessment;

      if (IsHubCapture(item)) // before the schemas: the values of "lsmsgpack-indexed" have theirs
      {
        assessment.Raise(ObjectConfidence.Certain, "The data is a capture of a SignalR connection: its messages have known fields.");
        return assessment;
      }

      if (RootObject.FindSchemaItems(item).Count > 0)
      {
        assessment.Raise(ObjectConfidence.Certain, "The data has an indexed schema.");
        return assessment;
      }

      assessment.Visit(item);
      return assessment;
    }

    private static bool IsHubCapture(MsgPackItem item)
    {
      if (item is MpHubMessage)
        return true;
      if (item is MpRoot root)
        for (int t = 0; t < root.Count; t++)
          if (root[t] is MpHubMessage)
            return true;
      return false;
    }

    private void Raise(ObjectConfidence confidence, string reason)
    {
      if (confidence <= Confidence)
        return;
      Confidence = confidence;
      Reason = reason;
    }

    /// <summary>
    /// Walks the kept items (PreservePackages, as the explorers read) as <see cref="Node.FromItem"/> would make them, without making the nodes:
    /// they would be most of the time and memory of an assessment. Containers without their items are visited as nodes.
    /// </summary>
    private void Visit(MsgPackItem item)
    {
      if (Confidence == ObjectConfidence.Certain || item is null)
        return;

      if (item is MpError error)
      {
        Visit(error.PartialItem); // what could be read up to the error
        return;
      }

      if (item is IMpCompressed compressed)
      {
        Visit(compressed.Body);
        return;
      }

      if (item is MpArray array)
      {
        MsgPackItem[] packed = array.PackedValues;
        if (packed is null || packed.Length != array.Count || packed.Length > 0 && packed[0] is null)
        {
          Visit(Node.FromItem(item)); // not kept: the values
          return;
        }
        for (int t = 0; t < packed.Length; t++)
          Visit(packed[t]); // null: a slot an error cut off, nil
        return;
      }

      if (item is MpMap map)
      {
        KeyValuePair<MsgPackItem, MsgPackItem>[] packed = map.PackedValues;
        if (packed is null || packed.Length != map.Count || packed.Length > 0 && packed[0].Key is null)
        {
          Visit(Node.FromItem(item));
          return;
        }
        AssessMap(new ItemEntries(packed));
        for (int t = 0; t < packed.Length; t++)
        {
          Visit(packed[t].Key);
          Visit(packed[t].Value);
        }
        return;
      }

      if (item is MpRoot root)
        for (int t = 0; t < root.Count; t++)
          Visit(root[t]);
    }

    private void Visit(Node node)
    {
      if (Confidence == ObjectConfidence.Certain)
        return;

      if (node.Kind == ValueKind.Array)
      {
        for (int t = 0; t < node.Elements.Length; t++)
          Visit(node.Elements[t]);
        return;
      }

      if (node.Kind != ValueKind.Map)
        return;

      AssessMap(new NodeEntries(node.Entries));
      for (int t = 0; t < node.Entries.Length; t++)
      {
        Visit(node.Entries[t].Key);
        Visit(node.Entries[t].Value);
      }
    }

    /// <summary>
    /// The entries of a map, as nodes or as items (generic over a struct: no allocation, no virtual calls).
    /// </summary>
    private interface IEntries
    {
      int Count { get; }

      /// <summary>
      /// The key when it is a string, null otherwise.
      /// </summary>
      string KeyText(int index);

      ValueKind ValueKind(int index);
    }

    private struct NodeEntries : IEntries
    {
      private readonly KeyValuePair<Node, Node>[] _entries;

      public NodeEntries(KeyValuePair<Node, Node>[] entries)
      {
        _entries = entries;
      }

      public int Count { get { return _entries.Length; } }

      public string KeyText(int index)
      {
        Node key = _entries[index].Key;
        return key.Kind == ObjectDebugger.ValueKind.String ? (string)key.Value : null;
      }

      public ValueKind ValueKind(int index)
      {
        return _entries[index].Value.Kind;
      }
    }

    private struct ItemEntries : IEntries
    {
      private readonly KeyValuePair<MsgPackItem, MsgPackItem>[] _entries;

      public ItemEntries(KeyValuePair<MsgPackItem, MsgPackItem>[] entries)
      {
        _entries = entries;
      }

      public int Count { get { return _entries.Length; } }

      public string KeyText(int index)
      {
        MsgPackItem key = _entries[index].Key;
        return Node.KindOfItem(key) == ObjectDebugger.ValueKind.String ? (string)Node.ValueOfItem(key) : null;
      }

      public ValueKind ValueKind(int index)
      {
        return Node.KindOfItem(_entries[index].Value);
      }
    }

    private void AssessMap<T>(T entries) where T : struct, IEntries
    {
      if (entries.Count == 0)
        return;

      // The serializer writes the type id first, under the key ""
      string first = entries.KeyText(0);
      ValueKind typeIdKind = entries.ValueKind(0);
      if (first != null && first.Length == 0 && (typeIdKind == ValueKind.Int || typeIdKind == ValueKind.String))
      {
        Raise(ObjectConfidence.Certain, "The data has type ids (the map key \"\").");
        return;
      }
      if (Confidence >= ObjectConfidence.High)
        return; // only type ids can raise it further: no key sets for the rest of the data (most of the time on large data)

      string[] keys = new string[entries.Count];
      bool names = true;
      for (int t = 0; t < keys.Length; t++)
      {
        keys[t] = entries.KeyText(t);
        if (keys[t] is null)
          return;
        names &= IsName(keys[t]);
      }
      Raise(ObjectConfidence.Low, "The data has maps with text keys.");
      if (!names)
        return;

      // Objects of one type have the same names, a dictionary's keys are data
      Array.Sort(keys, StringComparer.Ordinal);
      string keySet = string.Join("\0", keys);
      int count;
      _keySets.TryGetValue(keySet, out count);
      _keySets[keySet] = ++count;
      if (count > 1)
      {
        Raise(ObjectConfidence.High, string.Concat("Maps with the same names as keys (", Describe(keys), ") look like objects of one type."));
        return;
      }

      if (HasMixedValues(entries))
        Raise(ObjectConfidence.Medium, string.Concat("A map with names as keys (", Describe(keys), ") and values of different kinds looks like an object."));
    }

    /// <summary>
    /// Looks like a property name (any case convention), not like data (numbers, ids, dates, paths, text).
    /// </summary>
    private static bool IsName(string key)
    {
      if (key.Length == 0 || key.Length > MaxNameLength)
        return false;
      char first = key[0];
      if (!char.IsLetter(first) && first != '_' && first != '$' && first != '@')
        return false;
      for (int t = 1; t < key.Length; t++)
      {
        char c = key[t];
        if (!char.IsLetterOrDigit(c) && c != '_' && c != '-' && c != '$')
          return false;
      }
      Guid guid;
      return !Guid.TryParseExact(key, "D", out guid) && !Guid.TryParseExact(key, "N", out guid);
    }

    private static bool HasMixedValues<T>(T entries) where T : struct, IEntries
    {
      if (entries.Count < 2)
        return false;
      ValueKind? seen = null;
      for (int t = entries.Count - 1; t >= 0; t--)
      {
        ValueKind kind = entries.ValueKind(t);
        if (kind == ValueKind.Nil || kind == ValueKind.Error)
          continue;
        // A dictionary of numbers may hold integers and floats
        if (kind == ValueKind.Float || kind == ValueKind.Decimal)
          kind = ValueKind.Int;
        if (seen is null)
          seen = kind;
        else if (seen.Value != kind)
          return true;
      }
      return false;
    }

    private static string Describe(string[] keys)
    {
      if (keys.Length <= MaxKeysInReason)
        return string.Join(", ", keys);
      return string.Concat(string.Join(", ", keys, 0, MaxKeysInReason), ", ...");
    }
  }
}
