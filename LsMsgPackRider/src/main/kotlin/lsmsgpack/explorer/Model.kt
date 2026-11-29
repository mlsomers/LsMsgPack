package lsmsgpack.explorer

// What the inspector answers (LsMsgPack.Inspector's Model.cs as JSON, camelCase), read with Gson. Ids are indexes in the lists, -1 for none.
// Every parameter has a default, so Kotlin makes a constructor without parameters and Gson keeps the defaults of what the JSON leaves out (nulls are not written).

/**
 * The result of loading data: the MsgPack tree (within the display limit), the validation issues and the objects.
 * The bytes of the hex view are not asked for (hexBytes false): the explorer reads them from the file or has them.
 */
class LoadResult(
  var length: Long = 0,
  /** The parts of the data the inspector did not keep (the middle of values too large for practical debugging, a file beyond 256 MiB), in the order of the data */
  var skipped: List<SkippedRange> = emptyList(),
  /** In the order of the tree (depth first: a map entry is its key with the value below it) */
  var items: List<ItemModel> = emptyList(),
  /** More items than the display limit: the tree ends with a "Limit of ... reached" row */
  var truncated: Boolean = false,
  var displayLimit: Long = 0,
  var hasSchema: Boolean = false,
  /** None, Low, Medium, High or Certain */
  var objectConfidence: String? = null,
  var objectReason: String? = null,
  var issues: List<IssueModel> = emptyList(),
  /** Null when the objects are not shown */
  var objects: ObjectsModel? = null,
  /** The data could not be read at all (without "Keep processing after errors") */
  var error: String? = null
)

class SkippedRange(var offset: Long = 0, var length: Long = 0)

class ItemModel(
  var id: Int = 0,
  var parent: Int = -1,
  var text: String = "",
  /** nil, bool, int, float, bin, str, array, map, ext, error, root, index, tail, sidecar, message, prefix, handshake, compressed or other */
  var kind: String = "other",
  /** "key" or "value" for the items of a map entry, "chunk", "content" */
  var role: String? = null,
  var offset: Long = 0,
  var length: Long = 0,
  /** The type byte (red; 2 for the escape of a value of unknown length) and the length bytes after it (blue) */
  var typeBytes: Int = 0,
  var lengthBytes: Int = 0,
  /** The bytes that end a value of unknown length (red) */
  var endBytes: Int = 0,
  /** Read after a breaking error (gray) */
  var guess: Boolean = false,
  /** Part of the indexed schema */
  var schema: Boolean = false,
  /** Only the ends of the value were kept */
  var truncated: Boolean = false,
  var props: List<PropModel> = emptyList()
)

class PropModel(
  var category: String? = null,
  var name: String = "",
  var description: String? = null,
  var value: String? = null,
  /** The item a reference goes to (ReferenceHandling.Preserve), selected when the value is clicked */
  var link: Int? = null
)

class IssueModel(
  var item: Int = -1,
  /** The bytes another encoding would have saved */
  var bytes: Int = 0,
  /** Error, Warning, Comment, ReadAbortError or SecurityVulnerability */
  var severity: String = "",
  var message: String = ""
)

class ObjectsModel(
  var nodes: List<ObjectModel> = emptyList(),
  var truncated: Boolean = false,
  /** Per item the object node it belongs to (-1: look at the parent item, the root object when none has one) */
  var itemObjects: List<Int> = emptyList()
)

class ObjectModel(
  var id: Int = 0,
  var parent: Int = -1,
  var text: String = "",
  /** As for items; a dictionary entry is "entry", an object "map", a collection "array" */
  var kind: String = "other",
  var error: String? = null,
  /** The type is inferred from the shape of the data (no type id) */
  var guess: Boolean = false,
  /** The item selected with the object (-1 when it is not displayed) */
  var item: Int = -1,
  /** The bytes of the object, -1 when unknown */
  var start: Long = -1,
  var end: Long = -1,
  var props: List<PropModel> = emptyList()
)

class SearchResultModel(
  /** The matching items in the tree, in the order of the data */
  var displayed: List<Int> = emptyList(),
  /** All matching items, also those beyond the display limit */
  var total: Int = 0
)

/** How the data is read (the "load" request). */
data class LoadSettings(
  val continueOnError: Boolean = false,
  /** SwapIfCurrentSystemIsLittleEndian, NeverSwap or AlwaysSwap */
  val endian: String = "SwapIfCurrentSystemIsLittleEndian",
  /** 0: no limit */
  val displayLimit: Long = 1000,
  /** auto, show or hide */
  val objects: String = "auto",
  /** certain, high, medium or low: when "auto" shows the objects */
  val showObjectsAt: String = "high",
  val lsMsgPackExtensions: Boolean = true
)
