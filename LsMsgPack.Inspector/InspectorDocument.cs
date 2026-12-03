using LsMsgPack;
using LsMsgPackDebug;
using LsMsgPackDebug.Types.Extensions;
using ObjectDebugger;
using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text;

namespace LsMsgPackInspector
{
  public enum ObjectsMode
  {
    /// <summary>
    /// Shown when the data was likely written from objects (<see cref="InspectorSettings.ShowObjectsAt"/>), as the explorer does when data is loaded.
    /// </summary>
    Auto,
    Show,
    Hide
  }

  public class InspectorSettings
  {
    /// <summary>
    /// Keep reading after a breaking error ("Ignore errors" of the explorer).
    /// </summary>
    public bool ContinueOnError { get; set; }
    public EndianAction Endian { get; set; } = EndianAction.SwapIfCurrentSystemIsLittleEndian;
    public long DisplayLimit { get; set; } = 1000;
    public ObjectsMode Objects { get; set; } = ObjectsMode.Auto;

    /// <summary>
    /// <see cref="ObjectsMode.Auto"/> shows the objects from this confidence on (see <see cref="ObjectAssessment"/>).
    /// </summary>
    public ObjectConfidence ShowObjectsAt { get; set; } = ObjectConfidence.High;

    /// <summary>
    /// A str, bin or ext with a longer content only keeps its ends (<see cref="MsgPackSettings.TruncateValuesLargerThan"/>).
    /// </summary>
    public long LargeValueLimit { get; set; } = MsgPackSettings.PracticalDebuggingLimit;

    /// <summary>
    /// Read the extensions LsMsgPack writes ("LsMsgPack extensions" of the explorer): type 1 as a decimal, 5 as a reference, 6 as a DateTime, and streams (values of unknown length, the index and sidecar of a stream).
    /// Off: plain MsgPack as the specification defines it, for data of other writers that use these extension types for something else.
    /// </summary>
    public bool LsMsgPackExtensions { get; set; } = true;
  }

  /// <summary>
  /// One payload shown in the extension: what the explorer control (MsgPackExplorer's LsMsgPackExplorer) computes for its tree, hex view, property grid, validation list and objects pane, as a model for the webview.
  /// </summary>
  public class InspectorDocument
  {
    /// <summary>
    /// The most of a file that is kept for the hex view, whatever the file holds. The extension reads smaller files itself.
    /// </summary>
    private const long MaxFileHexBytes = 256 * 1024 * 1024;

    private byte[] _data = new byte[0];
    private string _path; // read from this file instead of _data
    private TrimmedData _trimmed; // while loading
    private MsgPackItem _item;
    private long _displayLimit;
    private long _nodeCount;
    private HashSet<MsgPackItem> _schemaItems = new HashSet<MsgPackItem>(ReferenceEqualityComparer.Instance); // by reference: a capture of "lsmsgpack-indexed" has one per value

    /// <summary>
    /// The displayed items (the tree nodes), their index is the id in the model.
    /// </summary>
    private readonly List<MsgPackItem> _items = new List<MsgPackItem>();
    private readonly Dictionary<MsgPackItem, int> _ids = new Dictionary<MsgPackItem, int>(ReferenceEqualityComparer.Instance);
    private readonly List<List<int>> _children = new List<List<int>>();

    /// <summary>
    /// Reads the data (or the data loaded before when null) with the settings.
    /// </summary>
    public LoadResult Load(byte[] data, InspectorSettings settings)
    {
      if (data != null)
      {
        _data = data;
        _path = null;
      }
      return Read(settings);
    }

    /// <summary>
    /// Reads a file without having all of it in memory, it may be larger than a .NET array can hold.
    /// </summary>
    public LoadResult LoadFile(string path, InspectorSettings settings)
    {
      _path = path;
      _data = null;
      return Read(settings);
    }

    private LoadResult Read(InspectorSettings settings)
    {
      _items.Clear();
      _inCompressed.Clear();
      _compressedBody = null;
      _ids.Clear();
      _children.Clear();
      _item = null;
      _schemaItems = new HashSet<MsgPackItem>(ReferenceEqualityComparer.Instance);
      _displayLimit = settings.DisplayLimit <= 0 ? long.MaxValue : settings.DisplayLimit;

      LoadResult result = new LoadResult() { Length = _data?.Length ?? 0, DisplayLimit = _displayLimit };
      if (_path is null && _data.Length == 0)
        return result;

      MsgPackSettings msgPackSettings = new MsgPackSettings()
      {
        DynamicallyCompact = false,
        PreservePackages = true,
        ContinueProcessingOnBreakingError = settings.ContinueOnError,
        EndianAction = settings.Endian,
        // The extensions of LsMsgPack: decimals (type 1), references (5), DateTimes (6), and values of unknown length and the index of a stream, as its MsgPackStreamWriter writes them
        CustomExtensionTypes = settings.LsMsgPackExtensions ? MsgPackSettings.Default_CustomExtensionTypes : new ICustomExt[0],
        ReadLsMsgPackExtensions = settings.LsMsgPackExtensions,
        ReadStreams = settings.LsMsgPackExtensions,
        ReadHubMessages = true, // a capture of a SignalR connection (only when the whole data is one): its handshake, length prefixes and messages
        Compression = LsMsgPack.Compression.Lz4Compression.Block, // LZ4 compressed bodies (either layout, MessagePack-CSharp's too) with their decompressed body
        TruncateValuesLargerThan = settings.LargeValueLimit
      };

      try
      {
        if (_path != null)
        {
          using (FileStream file = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
          {
            ReadItems(file, msgPackSettings, result);
            _trimmed = TrimmedData.Read(file, msgPackSettings.SkippedRanges, MaxFileHexBytes);
          }
          result.HexBytes = _trimmed.Bytes;
        }
        else
        {
          using (MemoryStream memory = new MemoryStream(_data, false))
            ReadItems(memory, msgPackSettings, result);
          _trimmed = TrimmedData.FromBytes(_data, msgPackSettings.SkippedRanges);
          if (_trimmed.Skipped.Length > 0)
            result.HexBytes = _trimmed.Bytes;
        }
      }
      catch (Exception ex)
      {
        result.Error = ex.Message;
        return result;
      }
      result.Length = _trimmed.Length;
      result.Skipped = _trimmed.Skipped;
      if (result.Error != null || ReferenceEquals(_item, null))
        return result;

      _schemaItems = new HashSet<MsgPackItem>(RootObject.FindSchemaItems(_item), ReferenceEqualityComparer.Instance);
      result.HasSchema = _schemaItems.Count > 0;
      ObjectAssessment assessment = ObjectAssessment.Assess(_item);
      result.ObjectConfidence = assessment.Confidence.ToString();
      result.ObjectReason = assessment.Reason;

      _nodeCount = 0;
      int rootId = AddItem(result, _item, -1, null, false);
      Traverse(result, rootId, _item);
      result.Truncated = _nodeCount > _displayLimit;

      Validate(result, rootId);
      RootObject objects = Reconstruct();
      ValidatePayload(result, objects, rootId);

      bool showObjects = settings.Objects == ObjectsMode.Show || settings.Objects == ObjectsMode.Auto && assessment.Confidence >= settings.ShowObjectsAt;
      if (showObjects)
        result.Objects = BuildObjects(objects);
      _trimmed = null;
      return result;
    }

    private void ReadItems(Stream source, MsgPackSettings settings, LoadResult result)
    {
      try
      {
        MpRoot root = MsgPackItem.UnpackMultiple(source, settings);
        _item = root?.Count == 1 ? root[0] : root;
      }
      catch (Exception ex)
      {
        result.Error = ex.Message;
      }
    }

    /// <summary>
    /// The items holding the text or the value it converts to (see <see cref="ItemSearch"/>).
    /// </summary>
    public SearchResultModel Search(string text, bool matchCase)
    {
      SearchResultModel result = new SearchResultModel();
      if (ReferenceEquals(_item, null) || string.IsNullOrEmpty(text))
        return result;

      List<MsgPackItem> matches = new List<MsgPackItem>();
      new ItemSearch(text, matchCase).FindAll(_item, matches);
      result.Total = matches.Count;
      foreach (MsgPackItem match in matches)
      {
        int id;
        if (_ids.TryGetValue(match, out id))
          result.Displayed.Add(id);
      }
      return result;
    }

    #region The MsgPack tree

    /// <summary>
    /// While the items of a decompressed body are added: the compressed body in the data that holds them (their offsets count in the decompressed bytes, the hex view selects the compressed body).
    /// </summary>
    private MsgPackItem _compressedBody;

    /// <summary>
    /// The items of decompressed bodies and the compressed body in the data that holds each.
    /// </summary>
    private readonly Dictionary<MsgPackItem, MsgPackItem> _inCompressed = new Dictionary<MsgPackItem, MsgPackItem>(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// The item whose bytes are in the data for this one: itself, or the compressed body it is decompressed from.
    /// </summary>
    private MsgPackItem InData(MsgPackItem item)
    {
      return !ReferenceEquals(item, null) && _inCompressed.TryGetValue(item, out MsgPackItem compressed) ? compressed : item;
    }

    private int AddItem(LoadResult result, MsgPackItem item, int parent, string role, bool schema)
    {
      int id = _items.Count;
      _items.Add(item);
      _children.Add(new List<int>());
      if (!ReferenceEquals(item, null))
        _ids[item] = id;
      if (parent >= 0)
        _children[parent].Add(id);

      ItemModel model = new ItemModel()
      {
        Id = id,
        Parent = parent,
        Role = role,
        Kind = GetKind(item),
        Schema = schema,
        Truncated = (item as MsgPackVarLen)?.IsTruncated ?? false
      };

      if (ReferenceEquals(item, null))
      {
        model.Text = "NULL";
        model.Guess = true;
      }
      else
      {
        model.Text = FirstLine(item.ToString());
        model.Guess = item.IsBestGuess;
        model.Offset = item.StoredOffset;
        model.Length = item.StoredLength;
        MpError error = item as MpError;
        MsgPackVarLen varLen = item as MsgPackVarLen;
        if (varLen != null && varLen.LengthUnknown)
        {
          // An escape sequence (0xC1 and its code) starts it, 0xC1 0xC0 ends it (not when an error cut it off)
          model.TypeBytes = 2;
          long end = item.StoredOffset + item.StoredLength;
          model.EndBytes = item.StoredLength >= 4 && _trimmed.At(end - 2) == 0xC1 && _trimmed.At(end - 1) == 0xC0 ? 2 : 0;
        }
        else
        {
          model.TypeBytes = item is MpRoot || item is MpHubHandshake || error != null && !ReferenceEquals(error.PartialItem, null) ? 0 : item is MpHubPrefix ? (int)item.StoredLength : 1;
          model.LengthBytes = varLen != null && !(item is MpHubHandshake) ? GetLengthBytes(item.TypeId) : 0;
        }
        model.Props = GetProperties(item);
        if (_compressedBody != null) // in a decompressed body: the hex view selects the compressed body
        {
          _inCompressed[item] = _compressedBody;
          model.Props.Add(new PropModel("Compression", "Decompressed offset", "The offset in the decompressed body (the hex view shows the compressed bytes).", item.StoredOffset.ToString(CultureInfo.InvariantCulture)));
          model.Offset = _compressedBody.StoredOffset;
          model.Length = _compressedBody.StoredLength;
          model.TypeBytes = 0;
          model.LengthBytes = 0;
          model.EndBytes = 0;
        }
      }
      result.Items.Add(model);
      return id;
    }

    /// <summary>
    /// The nodes of the explorer's tree (LsMsgPackExplorer.Traverse), up to the display limit.
    /// </summary>
    /// <param name="index">The index of a stream whose content this is (names its fields), null elsewhere</param>
    private void Traverse(LoadResult result, int id, MsgPackItem item, MpStreamIndex index = null)
    {
      _nodeCount++;
      if (_nodeCount > _displayLimit)
        return;
      if (ReferenceEquals(item, null))
        return;

      // The schema (or schema reference) is a direct child of the root, or the first element of a value of a SignalR message ("lsmsgpack-indexed"); everything in it belongs to it
      bool schema = result.Items[id].Schema;

      if (item is MpRoot root)
      {
        for (int t = 0; t < root.Count; t++)
        {
          int child = AddItem(result, root[t], id, null, schema || IsSchemaItem(root[t]));
          Traverse(result, child, root[t]);
          if (_nodeCount > _displayLimit)
            return;
        }
      }
      else if (item is IMpCompressed compressed)
      {
        if (item is MpArray blocks) // the extension with the lengths, then the blocks
        {
          MsgPackItem[] parts = blocks.PackedValues;
          for (int t = 0; t < parts.Length && !ReferenceEquals(parts[t], null); t++)
            AddItem(result, parts[t], id, t == 0 ? "lengths" : string.Concat("block ", t.ToString(CultureInfo.InvariantCulture)), false);
        }
        MsgPackItem outer = _compressedBody;
        _compressedBody = outer ?? item;
        try
        {
          int body = AddItem(result, compressed.Body, id, "decompressed", false);
          Traverse(result, body, compressed.Body, index);
        }
        finally
        {
          _compressedBody = outer;
        }
      }
      else if (item is MpArray array)
      {
        MsgPackItem[] elements = array.PackedValues;
        MpHubMessage message = item as MpHubMessage; // a SignalR message: its fields by name
        for (int t = 0; t < elements.Length; t++)
        {
          if (ReferenceEquals(elements[t], null))
            break; // the slots after an error were not read (the header claims them): they showed as NULL items, as if the data had them
          int child = AddItem(result, elements[t], id, message?.FieldName(t) ?? index?.NameOf(elements[t]), schema || IsSchemaItem(elements[t]));
          Traverse(result, child, elements[t], index);
          if (_nodeCount > _displayLimit)
            return;
        }
      }
      else if (item is MpMap map)
      {
        KeyValuePair<MsgPackItem, MsgPackItem>[] entries = map.PackedValues;
        for (int t = 0; t < entries.Length; t++)
        {
          if (ReferenceEquals(entries[t].Key, null))
            break; // not read, as for arrays
          int key = AddItem(result, entries[t].Key, id, "key", schema);
          Traverse(result, key, entries[t].Key, index);
          if (_nodeCount > _displayLimit)
            return;
          int value = AddItem(result, entries[t].Value, key, "value", schema);
          Traverse(result, value, entries[t].Value, index);
          if (_nodeCount > _displayLimit)
            return;
        }
      }
      else if (item is MpError error && !ReferenceEquals(error.PartialItem, null))
      {
        int child = AddItem(result, error.PartialItem, id, null, schema);
        Traverse(result, child, error.PartialItem, index);
      }
      else if (item is MpStreamIndex streamIndex && !ReferenceEquals(streamIndex.Content, null))
      {
        // The data of the index of a stream is one MsgPack array: its fields by name
        int child = AddItem(result, streamIndex.Content, id, "content", false);
        Traverse(result, child, streamIndex.Content, streamIndex);
      }
      else if (Chunks(item) is MsgPackItem[] chunks)
      {
        for (int t = 0; t < chunks.Length; t++)
        {
          _nodeCount++;
          if (_nodeCount > _displayLimit)
            return;
          AddItem(result, chunks[t], id, "chunk", schema);
        }
      }
    }

    /// <summary>
    /// The chunks of a str or bin of unknown length, null for other items.
    /// </summary>
    private static MsgPackItem[] Chunks(MsgPackItem item)
    {
      MpString str = item as MpString;
      if (str != null)
        return str.Chunks;
      MpBin bin = item as MpBin;
      return bin?.Chunks;
    }

    private bool IsSchemaItem(MsgPackItem item)
    {
      return _schemaItems.Count != 0 && _schemaItems.Contains(item);
    }

    private static string FirstLine(string text)
    {
      if (text is null)
        return string.Empty;
      int pos = text.IndexOfAny(LineEnds);
      return pos >= 0 ? text.Substring(0, pos) : text;
    }

    private static readonly char[] LineEnds = { '\r', '\n' };

    internal static string GetKind(MsgPackItem item)
    {
      if (ReferenceEquals(item, null)) return "nil";
      if (item is MpStreamIndex) return "index";
      if (item is MpStreamTail) return "tail";
      if (item is MpStreamSidecar) return "sidecar";
      if (item is MpHubMessage) return "message";
      if (item is MpHubPrefix) return "prefix";
      if (item is MpHubHandshake) return "handshake";
      if (item is IMpCompressed) return "compressed";
      Type typ = item.GetType();
      if (typ == typeof(MpNull)) return "nil";
      if (typ == typeof(MpBool)) return "bool";
      if (typ == typeof(MpInt)) return "int";
      if (typ == typeof(MpFloat) || typ == typeof(MpDecimal)) return "float"; // a decimal is a number too, as in the Windows explorer
      if (typ == typeof(MpBin)) return "bin";
      if (typ == typeof(MpString)) return "str";
      if (typ == typeof(MpArray)) return "array";
      if (typ == typeof(MpMap)) return "map";
      if (typ == typeof(MpError)) return "error";
      if (typ == typeof(MpRoot)) return "root";
      if (item is MpExt) return "ext"; // also timestamps and custom extensions
      return "other";
    }

    /// <summary>
    /// The bytes holding the length after the type byte (blue in the hex view).
    /// </summary>
    private static int GetLengthBytes(MsgPackTypeId typeId)
    {
      switch (typeId)
      {
        case MsgPackTypeId.MpBin8: return 1;
        case MsgPackTypeId.MpBin16: return 2;
        case MsgPackTypeId.MpBin32: return 4;
        case MsgPackTypeId.MpStr8: return 1;
        case MsgPackTypeId.MpStr16: return 2;
        case MsgPackTypeId.MpStr32: return 4;
        case MsgPackTypeId.MpMap16: return 2;
        case MsgPackTypeId.MpMap32: return 4;
        case MsgPackTypeId.MpArray16: return 2;
        case MsgPackTypeId.MpArray32: return 4;
        case MsgPackTypeId.MpExt8: return 1;
        case MsgPackTypeId.MpExt16: return 2;
        case MsgPackTypeId.MpExt32: return 4;
        default: return 0;
      }
    }

    /// <summary>
    /// The browsable properties of the item, as the property grid of the explorer shows them.
    /// </summary>
    private static List<PropModel> GetProperties(MsgPackItem item)
    {
      PropertyDescriptor[] descriptors = BrowsableProperties(item);
      List<PropModel> props = new List<PropModel>(descriptors.Length + 1); // one more: the offset in a decompressed body
      for (int t = 0; t < descriptors.Length; t++)
      {
        PropertyDescriptor descriptor = descriptors[t];
        string text;
        try
        {
          text = FormatProperty(descriptor, descriptor.GetValue(item));
        }
        catch (Exception ex)
        {
          text = string.Concat("(", ex.Message, ")");
        }
        props.Add(new PropModel(descriptor.Category, descriptor.DisplayName, descriptor.Description, text));
      }
      return props;
    }

    /// <summary>
    /// The browsable properties of the item's type, looked up once per type: TypeDescriptor's lookup per item would be a third of a load without a display limit.
    /// The items have no custom type descriptors or providers, so the properties are the same for every item of a type.
    /// </summary>
    private static PropertyDescriptor[] BrowsableProperties(MsgPackItem item)
    {
      Type type = item.GetType();
      PropertyDescriptor[] descriptors;
      lock (_browsable)
        if (_browsable.TryGetValue(type, out descriptors))
          return descriptors;
      PropertyDescriptorCollection collection = TypeDescriptor.GetProperties(item, new Attribute[] { BrowsableAttribute.Yes });
      descriptors = new PropertyDescriptor[collection.Count];
      collection.CopyTo(descriptors, 0);
      lock (_browsable)
        _browsable[type] = descriptors;
      return descriptors;
    }

    private static readonly Dictionary<Type, PropertyDescriptor[]> _browsable = new Dictionary<Type, PropertyDescriptor[]>();

    private static string FormatProperty(PropertyDescriptor descriptor, object value)
    {
      const int maxText = 10000;
      if (value is null)
        return "(null)";
      if (value is byte[] || value is MpExt)
        return PrimitiveObject.FormatValue(value);
      if (value is string text)
        return text.Length > maxText ? string.Concat(text.Substring(0, maxText), "...") : text;
      if (value is Array array)
        return string.Concat(value.GetType().GetElementType().Name, "[] (", array.Length.ToString(CultureInfo.InvariantCulture), array.Length == 1 ? " item)" : " items)");
      if (value is MsgPackItem item)
        return FirstLine(item.ToString());
      if (value is ICollection collection)
        return string.Concat(value.GetType().Name, " (", collection.Count.ToString(CultureInfo.InvariantCulture), " items)");

      TypeConverter converter = descriptor.Converter;
      if (converter != null && converter.CanConvertTo(typeof(string)))
      {
        string converted = converter.ConvertToString(null, CultureInfo.CurrentCulture, value);
        if (converted != null)
          return converted;
      }
      return PrimitiveObject.FormatValue(value);
    }

    #endregion

    #region Validation

    /// <summary>
    /// The issues of the displayed items, in the order of the explorer's list (an item after the items in it).
    /// </summary>
    private void Validate(LoadResult result, int id)
    {
      foreach (int child in _children[id])
        Validate(result, child);

      MsgPackItem item = _items[id];
      if (ReferenceEquals(item, null))
        return;
      // A chunk's size is the writer's choice, the tail of a stream index has fixed types (found from the end of the stream)
      ItemModel model = result.Items[id];
      if (model.Role == "chunk" || model.Parent >= 0 && _items[model.Parent] is MpStreamTail)
        return;

      MsgPackValidation.ValidationItem[] issues = MsgPackValidation.ValidateItem(item, _displayLimit);
      for (int t = issues.Length - 1; t >= 0; t--)
      {
        if (issues.Length - t > _displayLimit)
          return;
        result.Issues.Add(new IssueModel()
        {
          Item = id,
          Bytes = issues[t].WastedBytes,
          Severity = issues[t].Severity.ToString(),
          Message = issues[t].Message
        });
      }
    }

    /// <summary>
    /// The issues of the schema, the type ids and the places declared as object (<see cref="PayloadValidation"/>), after those of the items.
    /// An issue about an item that is not displayed is shown with the root.
    /// </summary>
    private void ValidatePayload(LoadResult result, RootObject objects, int rootId)
    {
      List<MsgPackValidation.ValidationItem> issues;
      try
      {
        issues = PayloadValidation.Validate(objects);
      }
      catch (Exception ex)
      {
        issues = new List<MsgPackValidation.ValidationItem>() { new MsgPackValidation.ValidationItem(_item, MsgPackValidation.ValidationSeverity.Error, 0, "Validation failed: ", ex.Message) };
      }
      for (int t = 0; t < issues.Count && t < _displayLimit; t++)
      {
        result.Issues.Add(new IssueModel()
        {
          Item = GetDisplayedId(issues[t].Item) ?? rootId,
          Bytes = issues[t].WastedBytes,
          Severity = issues[t].Severity.ToString(),
          Message = issues[t].Message
        });
      }
    }

    #endregion

    #region Objects

    private RootObject Reconstruct()
    {
      RootObject root = new RootObject();
      try
      {
        root.Reconstruct(_item, null, _trimmed); // the data: schemas written once per stream are found by the references to them
      }
      catch (Exception ex)
      {
        // Errors are normally kept with the value they occurred in, this keeps what was reconstructed anyway
        root.AddError(ex.Message);
      }
      return root;
    }

    private ObjectsModel BuildObjects(RootObject root)
    {
      ObjectsModel model = new ObjectsModel();
      Dictionary<ComplexObject, int> objectIds = new Dictionary<ComplexObject, int>(ReferenceEqualityComparer.Instance);
      int rootId = AddObject(model, root, -1, objectIds);
      int count = 0;
      AddObjects(model, root, rootId, ref count, objectIds);
      model.Truncated = count >= _displayLimit;

      for (int t = 0; t < _items.Count; t++)
        model.ItemObjects.Add(-1);
      RegisterObjectItems(model, root, objectIds);
      return model;
    }

    private void AddObjects(ObjectsModel model, ComplexObject obj, int id, ref int count, Dictionary<ComplexObject, int> objectIds)
    {
      foreach (ComplexObject child in obj.Children)
      {
        if (count >= _displayLimit)
          return;
        count++;
        int childId = AddObject(model, child, id, objectIds);
        AddObjects(model, child, childId, ref count, objectIds);
      }
    }

    private int AddObject(ObjectsModel model, ComplexObject obj, int parent, Dictionary<ComplexObject, int> objectIds)
    {
      bool isRoot = obj is RootObject && obj.Parent is null;
      string text = obj.ToString();
      string entry = (obj as RootObject)?.EntryText;
      if (entry != null)
        text = string.Concat(entry, " : ", text);
      if (isRoot)
        text = string.Concat("Root : ", text);

      long start = -1;
      long end = -1;
      foreach (MsgPackItem reference in new[] { obj.FirstItemRef, obj.LastItemRef })
      {
        MsgPackItem item = InData(reference); // the objects of a decompressed body select the compressed body
        if (ReferenceEquals(item, null))
          continue;
        if (start < 0 || item.StoredOffset < start)
          start = item.StoredOffset;
        end = Math.Max(end, item.StoredOffset + item.StoredLength);
      }

      ObjectModel objectModel = new ObjectModel()
      {
        Id = model.Nodes.Count,
        Parent = parent,
        Text = text,
        Kind = GetObjectKind(obj, isRoot),
        Error = obj.Error,
        Guess = obj.Error is null && obj.TypeIsGuess,
        Item = GetDisplayedId(obj.FirstItemRef) ?? GetDisplayedId(obj.LastItemRef) ?? -1,
        Start = start,
        End = end,
        Props = GetObjectProperties(obj)
      };
      model.Nodes.Add(objectModel);
      objectIds[obj] = objectModel.Id;
      return objectModel.Id;
    }

    private int? GetDisplayedId(MsgPackItem item)
    {
      int id;
      if (!ReferenceEquals(item, null) && _ids.TryGetValue(item, out id))
        return id;
      return null;
    }

    private static string GetObjectKind(ComplexObject obj, bool isRoot)
    {
      if (obj.Error != null) return "error";
      if (isRoot) return "root";
      switch (obj.Kind)
      {
        case ObjectKind.Collection:
        case ObjectKind.Sequence: return "array";
        case ObjectKind.Entry: return "entry";
        case ObjectKind.Value: return GetValueKind(obj.ValueKind);
        default: return "map";
      }
    }

    private static string GetValueKind(ValueKind kind)
    {
      switch (kind)
      {
        case ValueKind.Nil: return "nil";
        case ValueKind.Bool: return "bool";
        case ValueKind.Int: return "int";
        case ValueKind.Float: return "float";
        case ValueKind.Bin: return "bin";
        case ValueKind.String: return "str";
        case ValueKind.Array: return "array";
        case ValueKind.Map: return "map";
        case ValueKind.Error: return "error";
        default: return "ext"; // extensions (timestamps, decimals)
      }
    }

    /// <summary>
    /// Inner objects are registered after their parent, so an item that belongs to both (the key of an entry and the key itself) selects the innermost.
    /// </summary>
    private void RegisterObjectItems(ObjectsModel model, ComplexObject obj, Dictionary<ComplexObject, int> objectIds)
    {
      int node;
      if (!objectIds.TryGetValue(obj, out node))
        return; // beyond the display limit, its items select the parent that holds them

      RegisterItem(model, obj.FirstItemRef, node);
      RegisterItem(model, obj.LastItemRef, node);
      foreach (PrimitiveObject member in obj.Members)
      {
        ComplexObject complex = member as ComplexObject;
        if (complex != null)
        {
          RegisterObjectItems(model, complex, objectIds);
        }
        else
        {
          RegisterItem(model, member.FirstItemRef, node);
          RegisterItem(model, member.LastItemRef, node);
        }
      }
    }

    private void RegisterItem(ObjectsModel model, MsgPackItem item, int node)
    {
      int? id = GetDisplayedId(item);
      if (id.HasValue)
        model.ItemObjects[id.Value] = node;
    }

    /// <summary>
    /// The primitive members of an object (the objects and collections are in the tree), as the property grid of the explorer's objects pane shows them.
    /// </summary>
    private List<PropModel> GetObjectProperties(ComplexObject obj)
    {
      List<PropModel> props = new List<PropModel>();

      const string objectCategory = "Object";
      props.Add(new PropModel(objectCategory, "Name", "The property name, [index] for an element of a collection.", string.IsNullOrEmpty(obj.Name) ? "(root)" : obj.Name));
      props.Add(new PropModel(objectCategory, "Path", "Where the object is in the tree.", obj.Path));
      props.Add(new PropModel(objectCategory, "Type", "The type name when the data tells it (a type id, or inferred from the indexed schema).", obj.TypeIsGuess ? string.Concat(obj.TypeText, " (inferred)") : obj.TypeText));
      props.Add(new PropModel(objectCategory, "Kind", "An object, collection, dictionary...", obj.Kind.ToString()));
      props.Add(new PropModel(objectCategory, "Members", "The number of properties, elements or entries.", obj.Members.Count.ToString(CultureInfo.InvariantCulture)));
      if (obj.FirstItemRef != null)
        props.Add(new PropModel(objectCategory, "Offset", "The offset of the first byte (of the key when it is a property of a map).", obj.FirstItemRef.StoredOffset.ToString(CultureInfo.InvariantCulture)));
      if (obj.Error != null)
        props.Add(new PropModel(objectCategory, "Error", obj.Error, obj.Error));

      RootObject root = obj as RootObject;
      if (root != null)
        AddSchema(root, props);

      foreach (PrimitiveObject member in obj.Members)
      {
        if (member is ComplexObject)
          continue;
        PropModel prop = new PropModel(GetCategory(obj, member), member.Name, Describe(member), member.DefaultText != null ? string.Concat(member.ValueText, " (left out: ", member.DefaultText, ")") : member.ValueText);
        if (member.ReferenceTarget != null)
          prop.Link = GetDisplayedId(member.ReferenceTarget.LastItemRef) ?? GetDisplayedId(member.ReferenceTarget.FirstItemRef);
        props.Add(prop);
      }
      return props;
    }

    private static void AddSchema(RootObject root, List<PropModel> props)
    {
      for (int t = 0; t < root.Warnings.Count; t++)
        props.Add(new PropModel("Warnings", string.Concat("Warning ", (t + 1).ToString(CultureInfo.InvariantCulture)), root.Warnings[t], root.Warnings[t]));

      if (root.Schema is null)
        return;

      const string schemaCategory = "Schema";
      props.Add(new PropModel(schemaCategory, "Schema", "The indexed schema: type ids and property ids in the data are indexes of these names.", root.Schema.ToString()));
      if (root.Schema.RootType != null)
        props.Add(new PropModel(schemaCategory, "Root", "The declared type of the root (version 2 of the schema).", root.Schema.RootType.Format(root.Schema.Types)));
      foreach (SchemaType type in root.Schema.Types)
      {
        string text = type.Describe(root.Schema.Types);
        if (!type.IsUsed)
          text = string.Concat(text, " (no value found)");
        props.Add(new PropModel(schemaCategory, string.Concat("#", type.Index.ToString(CultureInfo.InvariantCulture), " ", type.Name), "The properties of the type, a property id is the index in this list.", text));
      }
    }

    private static string GetCategory(ComplexObject obj, PrimitiveObject member)
    {
      switch (obj.Kind)
      {
        case ObjectKind.Dictionary: return "Entries";
        case ObjectKind.Value: return "Value";
        case ObjectKind.Collection:
        case ObjectKind.Sequence:
          return member.Name != null && member.Name.StartsWith("[", StringComparison.Ordinal) ? "Elements" : "Properties";
        default: return "Properties";
      }
    }

    private static string Describe(PrimitiveObject member)
    {
      StringBuilder sb = new StringBuilder(member.TypeText);
      MsgPackItem valueItem = member.LastItemRef;
      if (valueItem != null)
        sb.Append(", MsgPack ").Append(MsgPackItem.GetOfficialTypeName(valueItem.TypeId)).Append(" at offset ").Append(valueItem.StoredOffset);
      if (member.DeclaredTypeText != null)
        sb.Append(", declared as ").Append(member.DeclaredTypeText);
      if (member.DefaultText != null)
        sb.Append(", left out: a reader gets ").Append(member.DefaultText);
      if (member.Error != null)
        sb.Append(Environment.NewLine).Append(member.Error);
      return sb.ToString();
    }

    #endregion
  }
}
