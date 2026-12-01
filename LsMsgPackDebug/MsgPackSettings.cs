using LsMsgPack;
using LsMsgPackDebug.Types.Extensions;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.Serialization;

namespace LsMsgPackDebug
{
  /// <summary>
  /// The settings of LsMsgPack: the format settings (<see cref="MsgPackOptions"/>, shared with other serializers) and the ones of the <see cref="MsgPackItem"/>s (custom extensions, debugging).
  /// </summary>
  public class MsgPackSettings : MsgPackOptions
  {
    /// <summary>
    /// Preserve the packaged (MsgPackItem) items in arrays and maps (in order to debug or inspect them in an editor)
    /// </summary>
    [IgnoreDataMember]
    public static bool Default_PreservePackages { get; set; } = false;

    /// <summary>
    /// After a breaking error (such as a type byte that is never used) the item tree goes on reading at the next byte: in an array or map the next item, at the top level the next value (a byte that started nothing is skipped). Nearly every byte starts a valid value, so what follows an error may be misread: it is marked IsBestGuess. For debugging (spotting several issues at once); the serializer throws at the first error whatever this says.
    /// </summary>
    [IgnoreDataMember]
    public static bool Default_ContinueProcessingOnBreakingError { get; set; } = false;

    /// <summary>
    /// Should inherit from BaseCustomExt, BaseCustomExtNonCached or AbstractCustomExt
    /// </summary>
    [IgnoreDataMember]
    public static ICustomExt[] Default_CustomExtensionTypes = new ICustomExt[]
    {
      new MpDecimal((MsgPackSettings)null)
    };

    internal bool _preservePackages = Default_PreservePackages;
    internal bool _continueProcessingOnBreakingError = Default_ContinueProcessingOnBreakingError;
    internal long _truncateValuesLargerThan = long.MaxValue;
    private readonly List<SkippedRange> _skippedRanges = new List<SkippedRange>();

    internal ICustomExt[] _customExtensionTypes = Default_CustomExtensionTypes;

    internal bool _readStreams;

    /// <summary>
    /// Read what the stream writers of LsMsgPack and the TypeScript client write (docs/Streaming.md): arrays, maps, str and bin of unknown length (the escape sequences of 0xC1 proposed in msgpack/msgpack#347),
    /// and at the root the index of a stream (<see cref="MpStreamIndex"/>), its tail (<see cref="MpStreamTail"/>) and sidecars (<see cref="MpStreamSidecar"/>). Off by default: 0xC1 is then an error, as the specification says.
    /// <para>The explorers turn it on. Writing is unchanged (lengths are always known).</para>
    /// </summary>
    [Category("Control")]
    [DisplayName("Read Streams")]
    [Description("Read arrays, maps, str and bin of unknown length (0xC1 escape sequences, msgpack/msgpack#347) and the index of a stream, as LsMsgPack's MsgPackStreamWriter writes them.")]
    [DefaultValue(false)]
    public bool ReadStreams
    {
      get { return _readStreams; }
      set { _readStreams = value; }
    }

    internal bool _readHubMessages;

    /// <summary>
    /// Data captured from a SignalR hub connection (the MessagePack hub protocols, "messagepack" and LsMsgPack.SignalR's "lsmsgpack") is read as its messages: the JSON handshake
    /// (<see cref="MpHubHandshake"/>), each length prefix (<see cref="MpHubPrefix"/>, a VarInt, not MsgPack) and message (<see cref="MpHubMessage"/>). Only when the whole data has that shape
    /// (<see cref="HubCapture.Recognize(System.IO.Stream)"/>), otherwise it is read as usual. Off by default; the explorers turn it on.
    /// </summary>
    [Category("Control")]
    [DisplayName("Read SignalR messages")]
    [Description("Read data captured from a SignalR hub connection (MessagePack hub protocol) as its handshake, length prefixes and messages, when the whole data has that shape.")]
    [DefaultValue(false)]
    public bool ReadHubMessages
    {
      get { return _readHubMessages; }
      set { _readHubMessages = value; }
    }

    internal bool _readLsMsgPackExtensions = true;

    /// <summary>
    /// Read the extension types LsMsgPack gives a meaning as such: 5 as a reference (<see cref="MpReference"/>, <see cref="LsMsgPack.ReferenceHandling.Preserve"/>) and 6 as a DateTime
    /// (<see cref="MpDateTime"/>, <see cref="LsMsgPack.DateTimeFormat.Native"/>). On by default; a custom extension of the code wins either way.
    /// <para>Off they stay an <see cref="MpExt"/>, for data of other writers that use these codes for something else (Nerdbank.MessagePack's big integers are type 6), and are not read into
    /// references or DateTimes. The explorers' "LsMsgPack extensions" switch sets it, with the decimal extension and <see cref="ReadStreams"/>.</para>
    /// </summary>
    [Category("Control")]
    [DisplayName("Read LsMsgPack Extensions")]
    [Description("Read extension type 5 as a reference and type 6 as a DateTime, as LsMsgPack writes them. Off: they stay plain extensions, for data of other writers that use these types for something else.")]
    [DefaultValue(true)]
    public bool ReadLsMsgPackExtensions
    {
      get { return _readLsMsgPackExtensions; }
      set { _readLsMsgPackExtensions = value; }
    }

    /// <summary>
    /// Preserve the packaged (MsgPackItem) items in arrays and maps (in order to debug or inspect them in an editor)
    /// </summary>
    [Category("Control")]
    [DisplayName("Preserve Packages")]
    [Description("Preserve the packaged (MsgPackItem) items in arrays and maps (in order to debug or inspect them in an editor)")]
    [DefaultValue(false)]
    public bool PreservePackages
    {
      get { return _preservePackages; }
      set { _preservePackages = value; }
    }

    /// <summary>
    /// After a breaking error (such as a type byte that is never used) the item tree goes on reading at the next byte: in an array or map the next item, at the top level the next value (a byte that started nothing is skipped). Nearly every byte starts a valid value, so what follows an error may be misread: it is marked IsBestGuess. For debugging (spotting several issues at once); the serializer throws at the first error whatever this says.
    /// </summary>
    [Category("Control")]
    [DisplayName("Continue Processing On Breaking Error")]
    [Description("After a breaking error (such as a type byte that is never used) the item tree goes on reading at the next byte: in an array or map the next item, at the top level the next value (a byte that started nothing is skipped). Nearly every byte starts a valid value, so what follows an error may be misread: it is marked IsBestGuess. For debugging (spotting several issues at once); the serializer throws at the first error whatever this says.")]
    [DefaultValue(false)]
    public bool ContinueProcessingOnBreakingError
    {
      get { return _continueProcessingOnBreakingError; }
      set { _continueProcessingOnBreakingError = value; }
    }

    /// <summary>
    /// What the explorers use for <see cref="TruncateValuesLargerThan"/>.
    /// </summary>
    public const long PracticalDebuggingLimit = 16 * 1024 * 1024;

    /// <summary>
    /// A str, bin or ext with a longer content in bytes only keeps its first and last 100 characters or bytes, the rest is passed without reading it into memory (<see cref="MsgPackVarLen.IsTruncated"/>, <see cref="SkippedRanges"/>).
    /// This is for looking at the data, not for reading objects from it. Off (<see cref="long.MaxValue"/>) by default: a value that does not fit a .NET array is then an error.
    /// </summary>
    [Category("Control")]
    [DisplayName("Truncate Values Larger Than")]
    [Description("A str, bin or ext with a longer content in bytes only keeps its first and last 100 characters or bytes, the rest is not read into memory.")]
    [DefaultValue(long.MaxValue)]
    public long TruncateValuesLargerThan
    {
      get { return _truncateValuesLargerThan; }
      set { _truncateValuesLargerThan = value; }
    }

    /// <summary>
    /// The bytes of the truncated values that were read with these settings and not kept, for <see cref="TrimmedData"/>.
    /// </summary>
    [Browsable(false)]
    public List<SkippedRange> SkippedRanges
    {
      get { return _skippedRanges; }
    }

    /// <summary>
    /// Should inherit from BaseCustomExt, BaseCustomExtNonCached or AbstractCustomExt
    /// </summary>
    public ICustomExt[] CustomExtensionTypes { get { return _customExtensionTypes; } set { _customExtensionTypes = value; } }

    /// <summary>
    /// A copy of the settings (the session caches of the indexed schema are not copied).
    /// </summary>
    public MsgPackSettings Clone()
    {
      return (MsgPackSettings)CloneOptions();
    }

    internal override bool HasCustomExtension(Type type)
    {
      ICustomExt[] extensions = _customExtensionTypes;
      for (int t = 0; t < extensions.Length; t++)
        if (extensions[t] != null && extensions[t].SupportsType(type))
          return true;
      return false;
    }

    internal override bool HasCustomExtensionCode(sbyte code)
    {
      ICustomExt[] extensions = _customExtensionTypes;
      for (int t = 0; extensions != null && t < extensions.Length; t++)
        if (extensions[t] != null && extensions[t].TypeSpecifier == code)
          return true;
      return false;
    }

    internal override byte[] SerializePlainValue(object value, Type type, EndianAction endianAction, bool byNames)
    {
      MsgPackSettings plain = Clone();
      plain.WithoutSchema(endianAction, byNames);
      return MsgPackSerializer.Serialize(value, type, plain);
    }

    [ThreadStatic]
    private static Buffers _threadBuffers;

    /// <summary>
    /// Buffers used during (de)serialization so they do not need to be allocated for each instance.
    /// <para>One set per thread, since settings are often shared between threads.</para>
    /// </summary>
    [IgnoreDataMember]
    internal Buffers Buffers
    {
      get { return _threadBuffers ?? (_threadBuffers = new Buffers()); }
    }
  }

  /// <summary>
  /// Reusable buffers, reduce some allocations
  /// </summary>
  public class Buffers
  {
    private List<byte> _BytesList = new List<byte>(200);
    public List<byte> BytesList { 
      get {
        _BytesList.Clear(); 
        return _BytesList; 
      }
    }

    public byte[] Bytes2 = new byte[2];
    public byte[] Bytes4 = new byte[4];
    public byte[] Bytes8 = new byte[8];
  }
}
