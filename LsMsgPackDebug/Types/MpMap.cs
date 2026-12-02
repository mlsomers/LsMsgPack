using LsMsgPack;
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using LsMsgPack.Meta;
using System.ComponentModel;
using System.Xml.Serialization;

namespace LsMsgPackDebug
{
  [Serializable]
  public class MpMap : MsgPackVarLen
  {

    public MpMap() : base() { }
    public MpMap(MsgPackSettings settings) : base(settings) { }

    public MpMap(KeyValuePair<object, object>[] val, MsgPackSettings settings) : this(settings)
    {
      value = val;
    }
    public MpMap(KeyValuePair<object, object>[] val, bool dynamicallyCompact = true) : this()
    {
      _settings = new MsgPackSettings() { _dynamicallyCompact = dynamicallyCompact };
      value = val;
    }

    KeyValuePair<object, object>[] value = new KeyValuePair<object, object>[0];
    private KeyValuePair<MsgPackItem, MsgPackItem>[] packedItems = new KeyValuePair<MsgPackItem, MsgPackItem>[0];

    public override int Count
    {
      get { return value.Length; }
    }

    public override MsgPackTypeId TypeId {
      get {
        if (_readTypeId != MsgPackTypeId.NeverUsed) return _readTypeId; // as the data has it, also a longer header than needed
#if !(SILVERLIGHT || WINDOWS_PHONE || NETFX_CORE || PORTABLE)
        return GetTypeId(value.LongLength);
#else
        return GetTypeId(value.Length);
#endif
      }
    }

    protected override MsgPackTypeId GetTypeId(long len)
    {
      if (len < 16) return MsgPackTypeId.MpMap4;
      if (len <= ushort.MaxValue) return MsgPackTypeId.MpMap16;
      return MsgPackTypeId.MpMap32;
    }

    public override object Value
    {
      get { return value; }
      set
      {
        _readTypeId = MsgPackTypeId.NeverUsed;
        if (ReferenceEquals(value, null))
        {
          this.value = new KeyValuePair<object, object>[0];
          return;
        }
        if (value.GetType() == typeof(Dictionary<object, object>)) // the generic enumerator does not box every entry
        {
          Dictionary<object, object> generic = (Dictionary<object, object>)value;
          this.value = new KeyValuePair<object, object>[generic.Count];
          int t = 0;
          foreach (KeyValuePair<object, object> entry in generic)
          {
            this.value[t] = entry;
            t++;
          }
        }
        else if (value is IDictionary dict)
        {
          this.value = new KeyValuePair<object, object>[dict.Count];
          int t = 0;
          foreach (DictionaryEntry entry in dict)
          {
            this.value[t] = new KeyValuePair<object, object>(entry.Key, entry.Value);
            t++;
          }
        }
        else if (value is KeyValuePair<object, object>[] pairs)
          this.value = pairs;
        else if (IsSubclassOfArrayOfRawGeneric(typeof(KeyValuePair<,>), value.GetType())) // KeyValuePair<TKey, TValue>[]
        {
          Array arr = (Array)value;
          Type pairType = arr.GetType().GetElementType();
          System.Reflection.PropertyInfo keyProp = pairType.GetProperty(nameof(KeyValuePair<object, object>.Key));
          System.Reflection.PropertyInfo valueProp = pairType.GetProperty(nameof(KeyValuePair<object, object>.Value));

          this.value = new KeyValuePair<object, object>[arr.Length];
          for (int t = arr.Length - 1; t >= 0; t--)
          {
            object pair = arr.GetValue(t);
            this.value[t] = new KeyValuePair<object, object>(keyProp.GetValue(pair), valueProp.GetValue(pair));
          }
        }
        else this.value = (KeyValuePair<object, object>[])value;
      }
    }

    public override T GetTypedValue<T>()
    {
      if (IsSubclassOfRawGeneric(typeof(Dictionary<,>), typeof(T)))
      {
        IDictionary dict = (IDictionary)Activator.CreateInstance(typeof(T), new object[] { value.Length });
        FillDictionary(dict);
        return (T)dict;
      }
      return base.GetTypedValue<T>();
    }

    internal void FillDictionary<T>(T dict) where T: IDictionary
    {
      for (int t = value.Length - 1; t >= 0; t--)
      {
        dict.Add(value[t].Key, value[t].Value);
      }
    }

    /// <summary>
    /// Preserved containers after reading the data (contains offset metadata for debugging).
    /// Depends on MsgPackVarLen.PreservePackages.
    /// </summary>
    [XmlIgnore]
    [Category("Data")]
    [DisplayName("Preserved Data")]
    [Description("Preserved containers after reading the data (contains offset metadata for debugging).\r\nDepends on MsgPackVarLen.PreservePackages.")]
    [Browsable(false)]
    public KeyValuePair<MsgPackItem, MsgPackItem>[] PackedValues
    {
      get
      {
        return packedItems;
      }
    }

    public override byte[] ToBytes()
    {
      ByteWriter bytes = new ByteWriter();// cannot estimate this one
      WriteTo(bytes);
      return bytes.ToArray();
    }

    internal override void WriteTo(ByteWriter bytes)
    {
      ThrowWhenItemsTruncated();
#if !(SILVERLIGHT || WINDOWS_PHONE || NETFX_CORE || PORTABLE)
      MsgPackTypeId typeId = GetTypeId(value.LongLength);
#else
      MsgPackTypeId typeId = GetTypeId(value.Length);
#endif
      if(typeId == MsgPackTypeId.MpMap4) bytes.Write(GetLengthBytes(typeId, value.Length));
      else {
        bytes.Write((byte)typeId);
#if !(SILVERLIGHT || WINDOWS_PHONE || NETFX_CORE || PORTABLE)
        WriteLength(bytes, value.LongLength, SupportedLengths.FromShortUpward);
#else
        WriteLength(bytes, value.Length, SupportedLengths.FromShortUpward);
#endif
      }
      for (int t = 0; t < value.Length; t++)
      {
        MsgPackItem key = value[t].Key as MsgPackItem ?? MsgPackItem.Pack(value[t].Key, _settings) ?? MsgPackSerializer.SerializeObject(value[t].Key, _settings); // may already be packed by the serializer
        MsgPackItem val = value[t].Value as MsgPackItem ?? MsgPackItem.Pack(value[t].Value, _settings) ?? MsgPackSerializer.SerializeObject(value[t].Value, _settings);
        key.WriteTo(bytes);
        val.WriteTo(bytes);
      }
    }

    public override MsgPackItem Read(MsgPackTypeId typeId, Stream data)
    {
      long len;
      _readTypeId = IsMasked(MsgPackTypeId.MpMap4, typeId, 0x0F, out len) ? MsgPackTypeId.MpMap4 : typeId;
      if (_readTypeId != MsgPackTypeId.MpMap4)
      {
        switch (typeId)
        {
          case MsgPackTypeId.MpMap16: len = ReadLen(data, 2); break;
          case MsgPackTypeId.MpMap32: len = ReadLen(data, 4); break;
          default: throw new MsgPackException($"MpMap does not support a type ID of {GetOfficialTypeName(typeId)}.", data.Position - 1, typeId);
        }
      }

      bool claimsMore;
      long slots = SlotsFor(data, len, 2, out claimsMore);
      CountContainer(len);
      value = new KeyValuePair<object, object>[slots];

      packedItems = new KeyValuePair<MsgPackItem, MsgPackItem>[slots];
      MpError firstError = null;
      for (int t = 0; t < len; t++)
      {
        MsgPackItem key = MsgPackItem.Unpack(data, _settings, _depth + 1);
        if (claimsMore)
          key = ClaimedMore(key, data, "map", len, "entries", t);
        MsgPackItem val;
        if (key is MpError)
        {
          if (_settings._continueProcessingOnBreakingError)
          {
            _settings.FileContainsErrors = true;
            if (data.Position >= data.Length) val = new MpNull(_settings);
            else val = MsgPackItem.Unpack(data, _settings, _depth + 1);
          }
          else val = new MpNull(_settings);
        }
        else
        {
          val = MsgPackItem.Unpack(data, _settings, _depth + 1);
          if (claimsMore)
            val = ClaimedMore(val, data, "map", len, "entries", t);
        }
        if (_settings._preservePackages) packedItems[t] = new KeyValuePair<MsgPackItem, MsgPackItem>(key, val);

        value[t] = new KeyValuePair<object, object>(key.UnpackedValue, val.UnpackedValue);

        MpError error = key as MpError ?? val as MpError;
        if (!(error is null))
        {
          if (firstError is null) firstError = error;
          if (!_settings._continueProcessingOnBreakingError)
            return new MpError(_settings, this, firstError);
          _settings.FileContainsErrors = true;
          // Nothing left for the other entries: each would be an error (a key error at the end used to go on for all of them)
          if (data.Position >= data.Length) return new MpError(_settings, this, firstError);
        }
      }
      if (!(firstError is null)) return new MpError(_settings, this, firstError);

      return this;
    }

    internal override MsgPackItem ReadUnknownLength(Stream data)
    {
      List<KeyValuePair<object, object>> entries = new List<KeyValuePair<object, object>>();
      _lengthUnknown = true;
      List<KeyValuePair<MsgPackItem, MsgPackItem>> packed = new List<KeyValuePair<MsgPackItem, MsgPackItem>>();
      MpError firstError = null;
      try
      {
        while (true)
        {
          bool end;
          MsgPackItem key = UnpackOrEnd(data, out end);
          if (end)
            break;
          long valueStart = data.Position;
          MsgPackItem val = UnpackOrEnd(data, out end);
          if (end)
          {
            MsgPackException misplaced = LsMsgPack.Streaming.Escape.MisplacedEnd("follows a key of a map, where its value belongs", valueStart);
            MpError misplacedError = new MpError(_settings, valueStart, MsgPackTypeId.NeverUsed, misplaced.Message);
            misplacedError.SetStoredRange(valueStart, 2);
            entries.Add(new KeyValuePair<object, object>(key.UnpackedValue, null));
            packed.Add(new KeyValuePair<MsgPackItem, MsgPackItem>(key, misplacedError));
            return new MpError(_settings, this, firstError ?? key as MpError ?? misplacedError);
          }
          entries.Add(new KeyValuePair<object, object>(key.UnpackedValue, val.UnpackedValue));
          packed.Add(new KeyValuePair<MsgPackItem, MsgPackItem>(key, val));
          MpError error = key as MpError ?? val as MpError;
          if (!(error is null))
          {
            if (firstError is null) firstError = error;
            if (!_settings._continueProcessingOnBreakingError || data.Position >= data.Length)
              return new MpError(_settings, this, firstError);
            _settings.FileContainsErrors = true;
          }
        }
      }
      finally
      {
        value = entries.ToArray();
        packedItems = _settings._preservePackages ? packed.ToArray() : new KeyValuePair<MsgPackItem, MsgPackItem>[entries.Count];
      }
      if (!(firstError is null)) return new MpError(_settings, this, firstError);
      return this;
    }

    public override string ToString() {
      if (_lengthUnknown)
        return $"Map of unknown length (0xC1 0x80 ... 0xC1 0xC0) of {value.Length} key-value pairs.";
#if !(SILVERLIGHT || WINDOWS_PHONE || NETFX_CORE || PORTABLE)
      return $"Map ({GetOfficialTypeName(TypeId)}) of {value.LongLength} key-value pairs.";
#else
      return string.Concat("Map (", GetOfficialTypeName(TypeId), ") of ", value.Length.ToString(), " key-value pairs.");
#endif
    }

  }
}
