using LsMsgPack;
using LsMsgPackDebug;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.IO;
using System.Linq;

namespace LsMsgPackUnitTests
{
  /// <summary>
  /// A str, bin, array or map that was read says the type byte of the data (the explorers color its length bytes by it), also when the header is longer than needed.
  /// </summary>
  [TestClass]
  public class ReadTypeIdTests
  {
    private static byte[] Hex(string hex)
    {
      hex = hex.Replace(" ", string.Empty);
      byte[] bytes = new byte[hex.Length / 2];
      for (int t = 0; t < bytes.Length; t++)
        bytes[t] = Convert.ToByte(hex.Substring(t * 2, 2), 16);
      return bytes;
    }

    private static MsgPackItem Read(string hex, MsgPackSettings settings = null)
    {
      return MsgPackItem.Unpack(new MemoryStream(Hex(hex), false), settings ?? new MsgPackSettings() { PreservePackages = true });
    }

    [TestMethod]
    [DataRow("A3 616263", MsgPackTypeId.MpStr5)]
    [DataRow("D9 03 616263", MsgPackTypeId.MpStr8)]
    [DataRow("DA 0003 616263", MsgPackTypeId.MpStr16)]
    [DataRow("DB 00000003 616263", MsgPackTypeId.MpStr32)]
    [DataRow("C4 02 0102", MsgPackTypeId.MpBin8)]
    [DataRow("C5 0002 0102", MsgPackTypeId.MpBin16)]
    [DataRow("C6 00000002 0102", MsgPackTypeId.MpBin32)]
    [DataRow("92 01 02", MsgPackTypeId.MpArray4)]
    [DataRow("DC 0002 01 02", MsgPackTypeId.MpArray16)]
    [DataRow("DD 00000002 01 02", MsgPackTypeId.MpArray32)]
    [DataRow("81 01 02", MsgPackTypeId.MpMap4)]
    [DataRow("DE 0001 01 02", MsgPackTypeId.MpMap16)]
    [DataRow("DF 00000001 01 02", MsgPackTypeId.MpMap32)]
    public void TypeId_AsTheDataHasIt(string hex, MsgPackTypeId expected)
    {
      MsgPackItem item = Read(hex);
      Assert.AreEqual(expected, item.TypeId);
      StringAssert.Contains(item.ToString(), MsgPackItem.GetOfficialTypeName(expected));

      // Writing gives the shortest header
      MsgPackItem written = MsgPackItem.Unpack(new MemoryStream(item.ToBytes(), false));
      Assert.AreEqual(((MsgPackVarLen)item).Count, ((MsgPackVarLen)written).Count);
      Assert.IsLessThanOrEqualTo(Hex(hex).Length, item.ToBytes().Length);
    }

    [TestMethod]
    public void TypeId_NewValue_ShortestForItsLength()
    {
      MpArray array = (MpArray)Read("DC 0002 01 02");
      array.Value = new object[] { 1 };
      Assert.AreEqual(MsgPackTypeId.MpArray4, array.TypeId);

      MpString str = (MpString)Read("DA 0003 616263");
      str.Value = "abcd";
      Assert.AreEqual(MsgPackTypeId.MpStr5, str.TypeId);

      MpBin bin = (MpBin)Read("C6 00000002 0102");
      bin.Value = new byte[] { 3 };
      Assert.AreEqual(MsgPackTypeId.MpBin8, bin.TypeId);

      MpMap map = (MpMap)Read("DF 00000001 01 02");
      map.Value = new System.Collections.Generic.KeyValuePair<object, object>[0];
      Assert.AreEqual(MsgPackTypeId.MpMap4, map.TypeId);
    }

    [TestMethod]
    public void TypeId_OfAnArrayThatEndsEarly_FromItsHeader()
    {
      MpError error = (MpError)Read("DC 0005 01");
      Assert.AreEqual(MsgPackTypeId.MpArray16, error.PartialItem.TypeId); // the data could fill one slot
    }

    [TestMethod]
    public void TypeId_OfChunks_AsTheDataHasThem()
    {
      MpString str = (MpString)Read("C1 A0 D9 02 6162 A1 63 C1 C0", new MsgPackSettings() { PreservePackages = true, ReadStreams = true });
      Assert.AreEqual("abc", str.Value);
      CollectionAssert.AreEqual(new[] { MsgPackTypeId.MpStr8, MsgPackTypeId.MpStr5 }, str.Chunks.Select(c => c.TypeId).ToArray());
    }

    [TestMethod]
    [DataRow("DE 0000", 2)]
    [DataRow("DD 00000000", 4)]
    [DataRow("DA 0000", 2)]
    [DataRow("C4 00", 1)]
    public void EmptyContainerWithALengthHeader_Wasted(string hex, int wasted)
    {
      MsgPackValidation.ValidationItem[] issues = MsgPackValidation.ValidateItem(Read(hex), 1000);
      Assert.IsTrue(issues.Any(i => i.Severity == MsgPackValidation.ValidationSeverity.Warning && i.WastedBytes == wasted), string.Join("; ", issues.Select(i => i.Message)));
    }
  }
}
