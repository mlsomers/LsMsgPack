using LsMsgPack;
using System;
using System.ComponentModel;
using System.IO;
using System.Text;
using System.Xml.Serialization;

namespace LsMsgPackDebug {
  [Serializable]
  public class MpError: MsgPackItem {

    internal MpError() : base() { }
    internal MpError(MsgPackSettings settings):base(settings) {
      settings.FileContainsErrors = true;
    }

    internal MpError(MsgPackSettings settings, Exception ex):this(settings) {
      value = ex;
    }

    /// <param name="nestedError">The first error item of the nested items (where the data broke)</param>
    internal MpError(MsgPackSettings settings, MsgPackItem partialItemWithNestedError, MpError nestedError) : this(settings, partialItemWithNestedError.StoredOffset, partialItemWithNestedError.TypeId,
      string.Concat("A nested item contains an error. ", settings._continueProcessingOnBreakingError
        ? "Inspect the PartialItem to view the part of the message that could be read. Since the option 'ContinueProcessingOnBreakingError' is used, the 'IsBestGuess' property of each subitem will indicate if it was read before or after the error."
        : "Inspect the PartialItem to view the part of the message that could be read.")) {
      PartialItem = partialItemWithNestedError;
      IsInNestedItem = true;
      NestedError = nestedError;
    }

    internal MpError(MsgPackSettings settings, params object[] exceptionMessage):this(settings, 0, MsgPackTypeId.NeverUsed, exceptionMessage) { }

    internal MpError(MsgPackSettings settings, long offset, MsgPackTypeId typeId, params object[] exceptionMessage):this(settings) {
      storedOffset = offset;
      value = new MsgPackException(string.Concat(exceptionMessage), offset, typeId);
    }

    [XmlText]
    [Category("Data")]
    [DisplayName("Partial Data")]
    [Description("Part of the data up to the point that it could be read.")]
    public MsgPackItem PartialItem { get; set; }

    /// <summary>
    /// True when the error occurred in an item of the <see cref="PartialItem"/> (an array or map), which has its own error item.
    /// False when it occurred here: the PartialItem, if any, is the item that was being read (e.g. a string at the end of the data).
    /// </summary>
    [Browsable(false)]
    public bool IsInNestedItem { get; private set; }

    /// <summary>
    /// For an error in a nested item (<see cref="IsInNestedItem"/>): the error item of that nested item, the first one when there were several (<see cref="MsgPackSettings.ContinueProcessingOnBreakingError"/>).
    /// Kept also without <see cref="MsgPackSettings.PreservePackages"/>, which the partial item needs to hold its items.
    /// </summary>
    [Browsable(false)]
    public MpError NestedError { get; private set; }

    /// <summary>
    /// The exception of the error where the data broke (following <see cref="NestedError"/>), as the serializer throws it: an exception of the limits for untrusted data
    /// (<see cref="MsgPackOptions.MaxDepth"/>, MaxObjects...) as it is, any other one as the item that met it wrapped it.
    /// </summary>
    internal Exception ToException() {
      MpError origin = this;
      while(origin.IsInNestedItem && !(origin.NestedError is null))
        origin = origin.NestedError;
      Exception ex = origin.value;
      Exception inner = ex.InnerException;
      if(inner is null)
        return ex;
      if(IsPassedOn(inner))
        return inner;
      MsgPackException read = ex as MsgPackException;
      if(!(read is null) && read.Message == ReadErrorMessage) // the reason in the message, where it is seen first
        return new MsgPackException(string.Concat(ReadErrorMessage.TrimEnd('.'), ": ", inner.Message), inner, read.Offset, read.TypeId);
      return ex;
    }

    public override MsgPackTypeId TypeId {
      get {
        return MsgPackTypeId.NeverUsed;
      }
    }

    Exception value;
    [XmlElement]
    public override object Value {
      get {
        return value;
      }
      set {
        if(value is Exception) {
          this.value = (Exception)value;
        } else {
          this.value = new MsgPackException(value.ToString());
        }
      }
    }

    public override byte[] ToBytes() {
      throw new MsgPackException("An error may be produced when decoding a MsgPack message. It cannot be written to a new package as-is.");
    }

    public override MsgPackItem Read(MsgPackTypeId typeId, Stream data) {
      throw new MsgPackException("An error may be produced when decoding a MsgPack message. It cannot be read directly from a stream.");
    }

    public override string ToString() {
      StringBuilder sb= new StringBuilder(value.Message);
      if(value is MsgPackException) {
        MsgPackException mpEx = (MsgPackException)value;
        if(mpEx.Offset > 0) sb.Append(Environment.NewLine).Append("  Offset = ").Append(mpEx.Offset);
        if(mpEx.TypeId != MsgPackTypeId.NeverUsed) sb.Append(Environment.NewLine).Append("  Type = ").Append(GetOfficialTypeName(mpEx.TypeId));
      }
      if(!ReferenceEquals(value.InnerException,null)) sb.Append(Environment.NewLine).Append("  InnerException = ").Append(value.InnerException.Message);
      return sb.ToString();
    }
  }
}