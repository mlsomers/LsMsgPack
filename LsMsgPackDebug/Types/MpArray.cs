using LsMsgPack;
using LsMsgPack.Meta;
using System;
using System.Collections.Generic;
using System.IO;

using System.ComponentModel;
using System.Xml.Serialization;

namespace LsMsgPackDebug
{
  [Serializable]
  public class MpArray : MsgPackVarLen
  {

    public MpArray() : base() { }
    public MpArray(MsgPackSettings settings) : base(settings) { }

    private Array value = new object[0];

    private MsgPackItem[] packedItems = new MsgPackItem[0];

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

    public override int Count
    {
      get { return value.Length; }
    }

    protected override MsgPackTypeId GetTypeId(long len)
    {
      if (len < 16) return MsgPackTypeId.MpArray4;
      if (len <= ushort.MaxValue) return MsgPackTypeId.MpArray16;
      return MsgPackTypeId.MpArray32;
    }

    public override object Value
    {
      get { return value; }
      set
      {
        _readTypeId = MsgPackTypeId.NeverUsed;
        if (ReferenceEquals(value, null))
        {
          this.value = (new object[0]);
        }
        else
        {
          this.value = (Array)value;
        }
      }
    }

    /// <summary>
    /// Preserved containers after reading the data (contains offset metadata for debugging).
    /// Depends on MsgPackVarLen.PreservePackages.
    /// </summary>
    [XmlIgnore]
    [Category("Data")]
    [DisplayName("Data")]
    [Description("Preserved containers after reading the data (contains offset metadata for debugging).\r\nDepends on MsgPackVarLen.PreservePackages.")]
    public MsgPackItem[] PackedValues
    {
      get
      {
        return packedItems;
      }
    }

    /// <summary>
    /// Takes the values (and the items, offsets) of an array that was read, for a derived type that recognizes it afterwards (<see cref="MpStreamTail"/>).
    /// </summary>
    internal void CopyFrom(MpArray read)
    {
      value = read.value;
      _depth = read._depth;
      packedItems = read.packedItems;
      _readTypeId = read._readTypeId;
      SetStoredRange(read.StoredOffset, read.StoredLength);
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
      if (typeId == MsgPackTypeId.MpArray4) bytes.Write(GetLengthBytes(typeId, value.Length));
      else {
        bytes.Write((byte)typeId);
#if !(SILVERLIGHT || WINDOWS_PHONE || NETFX_CORE || PORTABLE)
        WriteLength(bytes, value.LongLength, SupportedLengths.FromShortUpward);
#else
        WriteLength(bytes, value.Length, SupportedLengths.FromShortUpward);
#endif
      }
      MsgPackItem[] packed = value as MsgPackItem[]; // what the serializer builds: no Array.GetValue and casts per item
      Type elementType = null;
      FullPropertyInfo asgnType = null;
      for (int t = 0; t < value.Length; t++)
      {
        object instance = packed is null ? value.GetValue(t) : packed[t];
        MsgPackItem item = instance as MsgPackItem; // already packed by the serializer
        if (item is null)
        {
          if (elementType is null)
          {
            elementType = value.GetType().GetElementType();
            asgnType = new FullPropertyInfo(elementType);
          }
          item = MsgPackItem.Pack(instance, _settings, elementType) ?? MsgPackSerializer.SerializeObject(instance, _settings, asgnType);
        }
        item.WriteTo(bytes);
      }
    }

    public override MsgPackItem Read(MsgPackTypeId typeId, Stream data)
    {
      long len;
      _readTypeId = IsMasked(MsgPackTypeId.MpArray4, typeId, 0x0F, out len) ? MsgPackTypeId.MpArray4 : typeId;
      if (_readTypeId != MsgPackTypeId.MpArray4)
      {
        switch (typeId)
        {
          case MsgPackTypeId.MpArray16: len = ReadLen(data, 2); break;
          case MsgPackTypeId.MpArray32: len = ReadLen(data, 4); break;
          default: throw new MsgPackException($"MpArray does not support a type ID of {GetOfficialTypeName(typeId)}.", data.Position - 1, typeId);
        }
      }

      bool claimsMore;
      long slots = SlotsFor(data, len, 1, out claimsMore);
      CountContainer(len);
      object[] items = new object[slots]; // typed, Array.SetValue is slow
      value = items;
      packedItems = new MsgPackItem[slots];
      MpError firstError = null; // keep a local copy in order not to wrap all items after an error in error nodes (just the one the error occurred in, and all parents)
      for (int t = 0; t < len; t++)
      {
        MsgPackItem item = Unpack(data, _settings, _depth + 1);
        if (claimsMore)
          item = ClaimedMore(item, data, "array", len, "items", t);
        items[t] = item.UnpackedValue;
        if (_settings._preservePackages) packedItems[t] = item;
        MpError error = item as MpError;
        if (!(error is null))
        {
          if (firstError is null) firstError = error;
          if (_settings._continueProcessingOnBreakingError)
          {
            _settings.FileContainsErrors = true;
            if (data.Position >= data.Length) return new MpError(_settings, this, firstError);
          }
          else return new MpError(_settings, this, firstError);
        }
      }
      if (!(firstError is null)) return new MpError(_settings, this, firstError);
      // A body compressed in blocks (MsgPackOptions.Compression) where a payload's body starts, as LsMsgPack reads it
      if (_depth == 0 && len >= 2 && _settings._compression != null && items[0] is MpExt ext && ext.TypeSpecifier == LsMsgPack.Compression.MsgPackCompression.BlockArrayExtensionType)
        return new MpCompressedBlocks(this);
      return this;
    }

    internal override MsgPackItem ReadUnknownLength(Stream data)
    {
      List<object> items = new List<object>();
      _lengthUnknown = true;
      List<MsgPackItem> packed = new List<MsgPackItem>();
      MpError firstError = null;
      try
      {
        while (true)
        {
          bool end;
          MsgPackItem item = UnpackOrEnd(data, out end);
          if (end)
            break;
          items.Add(item.UnpackedValue);
          packed.Add(item);
          MpError error = item as MpError;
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
        value = items.ToArray();
        packedItems = _settings._preservePackages ? packed.ToArray() : new MsgPackItem[items.Count];
      }
      if (!(firstError is null)) return new MpError(_settings, this, firstError);
      return this;
    }

    public override string ToString()
    {
      if (_lengthUnknown)
        return $"Array of unknown length (0xC1 0x90 ... 0xC1 0xC0) of {value.Length} items.";
      return $"Array ({GetOfficialTypeName(TypeId)}) of {value.Length} items.";
    }
  }
}
