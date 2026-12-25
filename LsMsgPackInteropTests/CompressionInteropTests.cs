using LsMsgPack;
using LsMsgPack.Compression;
using MessagePack;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;

namespace LsMsgPackInteropTests
{
  /// <summary>
  /// LZ4 compression (MsgPackOptions.Compression, the package LsMsgPack.Lz4) against MessagePack-CSharp's <c>Lz4Block</c> and <c>Lz4BlockArray</c>: each library reads what the other writes,
  /// in both layouts. The compressed bytes themselves may differ: K4os and MessagePack-CSharp's native LZ4 find other matches, the decompressed bodies are the same.
  /// </summary>
  [TestClass]
  public class CompressionInteropTests
  {
    private static readonly MessagePackSerializerOptions Contractless = MpcOptions.Contractless;

    private static readonly MessagePackSerializerOptions[] TheirModes = new[] { Contractless.WithLz4Block(), Contractless.WithLz4BlockArray() };

    private static LsMsgPackSerializer Ours(MsgPackCompression compression)
    {
      LsMsgPackOptions options = LsMsgPackPresets.MessagePackCSharp();
      options.Compression = compression;
      return new LsMsgPackSerializer(options);
    }

    private static void AreEqual(List<Invoice> expected, List<Invoice> actual)
    {
      Assert.HasCount(expected.Count, actual);
      for (int t = 0; t < expected.Count; t++)
        Same.AssertEqual(expected[t], actual[t], expected[t].InvoiceNumber);
    }

    /// <param name="count">1 invoice is a few hundred bytes (one block), 1000 several hundred KB: MessagePack-CSharp splits those in blocks where its buffers' segments end</param>
    [TestMethod]
    [DataRow(1)]
    [DataRow(1000)]
    public void MessagePackCSharp_ReadsOurs(int count)
    {
      List<Invoice> invoices = Invoices.Create(count).ToList();
      foreach (MsgPackCompression compression in new[] { Lz4Compression.Block, Lz4Compression.BlockArray })
      {
        byte[] bytes = Ours(compression).Serialize(invoices);
        Assert.IsLessThan(Ours(null).Serialize(invoices).Length, bytes.Length);
        foreach (MessagePackSerializerOptions theirs in TheirModes)
          AreEqual(invoices, MessagePackSerializer.Deserialize<List<Invoice>>(bytes, theirs));
      }
    }

    [TestMethod]
    [DataRow(1)]
    [DataRow(1000)]
    public void LsMsgPack_ReadsTheirs(int count)
    {
      List<Invoice> invoices = Invoices.Create(count).ToList();
      foreach (MessagePackSerializerOptions theirs in TheirModes)
      {
        byte[] bytes = MessagePackSerializer.Serialize(invoices, theirs);
        foreach (MsgPackCompression compression in new[] { Lz4Compression.Block, Lz4Compression.BlockArray })
          AreEqual(invoices, Ours(compression).Deserialize<List<Invoice>>(bytes));
      }
    }

    /// <summary>
    /// The headers are MessagePack-CSharp's: ext 99 with the length as int32, or an array of ext 98 with the block lengths and a bin per block; bodies under 64 bytes are not compressed.
    /// </summary>
    [TestMethod]
    public void Headers_AsMessagePackCSharp()
    {
      List<Invoice> one = Invoices.Create(1).ToList();
      byte[] plain = Ours(null).Serialize(one);
      CollectionAssert.AreEqual(MessagePackSerializer.Serialize(one, Contractless), plain);

      byte[] block = Ours(Lz4Compression.Block).Serialize(one);
      byte[] theirBlock = MessagePackSerializer.Serialize(one, Contractless.WithLz4Block());
      byte[] array = Ours(Lz4Compression.BlockArray).Serialize(one);
      byte[] theirArray = MessagePackSerializer.Serialize(one, Contractless.WithLz4BlockArray());

      // ext 16 (4 bytes with its type 99), then the length of the body as int32
      foreach (byte[] bytes in new[] { block, theirBlock })
      {
        Assert.AreEqual(0xC8, bytes[0]);
        Assert.AreEqual(99, bytes[3]);
        Assert.AreEqual(0xD2, bytes[4]);
        Assert.AreEqual(plain.Length, BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(5)));
      }

      // [ext 98 of the length per block, a bin per block]: MessagePack-CSharp starts with a small block, so it has more of them
      Assert.AreEqual(0x92, array[0], "one block");
      foreach (byte[] bytes in new[] { array, theirArray })
      {
        MessagePackReader reader = new MessagePackReader(bytes);
        int blocks = reader.ReadArrayHeader() - 1;
        Assert.AreEqual(98, reader.ReadExtHeader().TypeCode);
        int total = 0;
        for (int t = 0; t < blocks; t++)
          total += reader.ReadInt32();
        Assert.AreEqual(plain.Length, total, "the lengths of the blocks");
        for (int t = 0; t < blocks; t++)
          Assert.IsNotEmpty(reader.ReadBinary());
        Assert.AreEqual(bytes.Length, reader.BytesConsumed, "nothing after the blocks");
        reader.Dispose();
      }

      List<int> small = new List<int> { 1, 2, 3 };
      CollectionAssert.AreEqual(MessagePackSerializer.Serialize(small, Contractless.WithLz4Block()), Ours(Lz4Compression.Block).Serialize(small));
    }
  }
}
