using LsMsgPack;
using LsMsgPackDebug;
using LsMsgPackDebug.Types.Extensions;
using MessagePack;
using MessagePack.Formatters;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json;
using SerializerFoundation;
using System;
using System.Buffers;
using System.Runtime.InteropServices;

namespace LsMsgPackInteropTests
{
  /// <summary>
  /// Lets MessagePack-CSharp read (and write) LsMsgPack's decimal: extension type 1 with the 16 bytes of System.Decimal (little-endian).
  /// </summary>
  public sealed partial class LsMsgPackDecimalFormatter<TWriteBuffer, TReadBuffer> : IMessagePackFormatter<TWriteBuffer, TReadBuffer, decimal>
  {
    public void Initialize(MessagePackFormatterResolver resolver) { }

    public void Serialize(ref TWriteBuffer buffer, ref SerializeState state, decimal value)
    {
      byte[] bytes = new byte[16];
      MemoryMarshal.Write(bytes, in value);
      buffer.WriteExtHeader(1, bytes.Length);
      buffer.WriteRaw(bytes);
    }

    public void Deserialize(ref TReadBuffer buffer, ref DeserializeState state, ref decimal value)
    {
      (sbyte typeCode, int length) = buffer.ReadExtHeader();
      if (typeCode != 1 || length != 16)
        throw new MessagePackSerializationException($"Expected an LsMsgPack decimal (extension type 1, 16 bytes) but found extension type {typeCode} ({length} bytes)");
      if (!buffer.TryGetSpan(length, out ReadOnlySpan<byte> bytes))
        throw new MessagePackSerializationException("The LsMsgPack decimal is truncated");
      value = MemoryMarshal.Read<decimal>(bytes);
      buffer.Advance(length);
    }
  }

  /// <summary>
  /// Guids as bin 16 in the order of Guid.ToByteArray(), like LsMsgPack, and decimals as asked for. MessagePackFormatterFactory.DotNetOptimized has the same Guid,
  /// but changes DateTime, DateTimeOffset and BitArray with it.
  /// </summary>
  public sealed partial class BinaryFormatterFactory : MessagePackFormatterFactory
  {
    public enum Decimals { Text, Binary, LsMsgPack }

    private readonly Decimals _decimals;

    public BinaryFormatterFactory(Decimals decimals)
    {
      _decimals = decimals;
    }

    public override object CreateFormatter<TWriteBuffer, TReadBuffer>(Type type)
    {
      if (type == typeof(Guid))
        return new DotNetOptimizedGuidFormatter<TWriteBuffer, TReadBuffer>();
      if (type == typeof(decimal) && _decimals == Decimals.Binary)
        return new DotNetOptimizedDecimalFormatter<TWriteBuffer, TReadBuffer>();
      if (type == typeof(decimal) && _decimals == Decimals.LsMsgPack)
        return new LsMsgPackDecimalFormatter<TWriteBuffer, TReadBuffer>();
      return null;
    }
  }

  /// <summary>
  /// The options of MessagePack-CSharp the tests share: one instance each, the resolver holds the formatters.
  /// </summary>
  internal static class MpcOptions
  {
    /// <summary>
    /// Classes without attributes as maps keyed by names, nothing else configured.
    /// </summary>
    public static readonly MessagePackSerializerOptions Contractless = Create(MessagePackFormatterFactory.Default.WithContractless());

    public static MessagePackSerializerOptions Create(params MessagePackFormatterFactory[] factories)
    {
      return new MessagePackSerializerOptions(new MessagePackFormatterResolver(factories));
    }

    /// <summary>
    /// The formatters of MessagePack-CSharp's source generator first (Default would find them too), after checking that it made one for these types.
    /// </summary>
    public static MessagePackSerializerOptions Generated(params Type[] types)
    {
      foreach (Type type in types)
        Assert.IsNotNull(SourceGeneratedFormatterFactory.Instance.CreateFormatter<BufferWriterWriteBuffer, ReadOnlySpanReadBuffer>(type), $"MessagePack-CSharp's source generator did not run for {type.Name}");
      return Create(SourceGeneratedFormatterFactory.Instance, MessagePackFormatterFactory.Default);
    }
  }

  /// <summary>
  /// Lets LsMsgPack read the Guids Nerdbank.MessagePack writes: extension type 2 with the bytes in big-endian (RFC 4122) order.
  /// <para>LsMsgPack itself keeps writing a Guid as bin 16 (the order of Guid.ToByteArray()), a custom extension is only used for reading them.</para>
  /// </summary>
  public class NerdbankGuidExtension : BaseCustomExt<NerdbankGuidExtension, Guid>
  {
    public NerdbankGuidExtension() : base() { }

    public NerdbankGuidExtension(MsgPackSettings settings) : base(settings) { }

    protected override sbyte DefaultTypeSpecifier { get { return 2; } }

    public override Guid FromBytes(byte[] bytes)
    {
      return new Guid(bytes, bigEndian: true);
    }

    public override byte[] GetBytes(Guid item)
    {
      byte[] bytes = new byte[16];
      item.TryWriteBytes(bytes, bigEndian: true, out _);
      return bytes;
    }
  }

  internal static class Same
  {
    private static readonly JsonSerializerSettings Utc = new JsonSerializerSettings() { DateTimeZoneHandling = DateTimeZoneHandling.Utc };

    /// <summary>
    /// Compares as JSON with the dates in UTC: MsgPack timestamps do not keep the DateTimeKind (LsMsgPack returns the Kind of ReadDateTimeKind, UTC by default like the others).
    /// </summary>
    public static void AssertEqual(object expected, object actual, string message = "")
    {
      Assert.AreEqual(JsonConvert.SerializeObject(expected, Utc), JsonConvert.SerializeObject(actual, Utc), message);
    }
  }

  [TestClass]
  public static class LsEquivalents
  {
    [AssemblyInitialize]
    public static void Register(TestContext context)
    {
      LsMsgPackUnitTests.LsSerializer.ExtensionEquivalents.Add(ext => ext is NerdbankGuidExtension ? new LsMsgPack.Extensions.NerdbankGuidExtension() : null); // LsMsgPack has it built in
    }
  }
}
