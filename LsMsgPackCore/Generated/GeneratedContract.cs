using System.ComponentModel;

namespace LsMsgPack.Generated
{
  /// <summary>
  /// The versions of the contract between the code of the source generator (compiled into the user's assembly) and the runtime: generated code says which version it was generated for,
  /// the runtime uses it when the version is between <see cref="MinSupported"/> and <see cref="Current"/>, otherwise it ignores it (the runtime plans are used: slower, never broken).
  /// <para>An additive change (a new feature of the generated code) raises <see cref="Current"/> only: new capabilities are optional virtual members whose default means "not provided",
  /// and the members older generated code calls stay. A breaking change raises <see cref="MinSupported"/> too. Never add abstract members to the types generated code derives from:
  /// generated code of an older version would not load.</para>
  /// </summary>
  [EditorBrowsable(EditorBrowsableState.Never)]
  public static class GeneratedContract
  {
    /// <summary>
    /// The version the generator of this release writes.
    /// </summary>
    public const int Current = 8; // 2: ReadPositional sets the value of a nil (October 2026); 3: structs (GeneratedValues.Struct, GeneratedStructCode), the loop over the values of a map (ReadMap), types described when looked up (GeneratedContext.Describe) and typed sets, dictionaries and collection interfaces without dynamic code (GeneratedValues.HashSet, Dictionary, CollectionInterface), November 2026; 4: fields, described with the factories of properties (GeneratedType.FindMember), unrolled maps and trimmed arrays, Guids and decimals in the plan's formats (LsMsgPack's GeneratedCapabilities), November 2026; 5: maps keyed by names read straight-line (LsMsgPack's GeneratedIO.NamesInOrder, KeyIs, LongKeyIs), collections in bulk (GeneratedValues.BulkArray, BulkList, BulkHashSet), November 2026; 6: DateTimes in the plan's format (LsMsgPack's GeneratedCapabilities.DateTimeFormats, GeneratedWritePlan.DateTimestamp, MsgPackWriter.NativeDateTime), November 2026; 7: numbers in runs and small objects of numbers written within the object that has them (LsMsgPack's MsgPackRun, GeneratedCapabilities.Runs, GeneratedWritePlan.Nested, NestedKeys), December 2026; 8: arrays, maps with the indexed schema and small objects of numbers read straight-line with the position in a local (LsMsgPack's MsgPackReadRun, GeneratedCapabilities.ReadRuns, GeneratedReadPlan.Limit, KeysInOrder, NestedItems, NestedEntries, GeneratedIO.Item, EntryValue), December 2026

    /// <summary>
    /// The oldest version of generated code this runtime still uses.
    /// </summary>
    public const int MinSupported = 1;

    public static bool IsSupported(int version)
    {
      return version >= MinSupported && version <= Current;
    }
  }
}
