# Changelog

## Unreleased

- Opening data is faster and takes less memory: invoices and small dictionaries 1.4-1.8x as fast, a 34 MB file in 3.6 instead of 5.6 seconds with at most 2.0 instead of 3.2 GB. Text that is not all ASCII is decoded in one pass.
- The tree, the properties and the hex colors show the type byte of the data, not the shortest type for the value: an array 16 of two items is no longer shown as a fixarray, its length bytes are colored, and an empty array or map with a length header gets the warning about its wasted bytes.
- Data that ends early says what it claims: "the array claims 1000 items, the data ends after 3", "the value claims 16 bytes, the data has 10 left".
- MCP server: `msgpack_read_as_class` names the error where the data broke instead of "the data has an error", and reads collections written by their properties (`[SerializeEnumerable]` with `SerializeProperties`) into another class.

## 2026.11.24

- The toolbar has a **File** menu (Open from clipboard, Open from file, Save, Copy hex, Copy base64) and a **View** menu (Ignore errors, LsMsgPack extensions, Objects, Display limit, Endian) instead of a button or list for each.
- **MsgPack: Explore Bytes from Clipboard** is also in the **...** menu of the editor title bar.

## 2026.11.18

- **LsMsgPack extensions** toggle (on by default): extension type 1 as a decimal, 5 as a reference, 6 as a DateTime, and the streams LsMsgPack writes. Off: plain MsgPack, for data of other writers that use these extension types for something else.
- LsMsgPack's DateTime (extension type 6, the default of `DateTimeFormat.Native`) is shown with its Kind; the properties show dates in ISO 8601 (`o`) instead of the machine's culture.

## 2026.11.3

- Debug sessions of Microsoft's Unity extension (`vstuc`) are read as .NET: faster than through the elements in the Variables view, and an AI agent can read a `SchemaStore` there.
- Values that are too large for practical debugging: a str, bin or ext above 16 MiB keeps its first and last 100 characters or bytes, its icon gets a mark, the properties show its original length and the hex view has a row of dots for the bytes in between. Files above 256 MiB are read by the inspector itself, so they can be larger than 2 GB and hold values up to the 4 GB of the specification. Of such a file the hex view shows at most 256 MiB after leaving out those values, **Copy** is refused.
- Streams of LsMsgPack's `MsgPackStreamWriter` (and the TypeScript client's): arrays, maps, str and bin of unknown length (the `0xC1` escape sequences of msgpack/msgpack#347; the escape and end bytes red in the hex view, the chunks of a str or bin in the tree), the stream's index with its fields by name, its tail (CRC-32 checked) and sidecars, payloads named after their entries in the objects pane, and schemas written once per stream found by the references to them.

## 2026.10.22

- First version: the MsgPack Explorer of the Visual Studio visualizer for VS Code. Item tree, hex view, properties, objects (indexed schema), search, display limit, endianness and ignore errors (without it the reading stops at the first error).
- Reads `byte[]`, streams, `List<byte>` and other `IEnumerable<byte>`, `Memory<byte>`, HTTP content and (base64) strings while debugging .NET, typed arrays and buffers in JavaScript, bytes in Python, and array elements in any debugger. **View as MsgPack** in the context menus of the Variables and Watch views, and of the editor while the program is paused (the selection, or the expression under the cursor).
- Opens `.msgpack` files, and bytes written as text from the clipboard or the selection (hex, also in groups of different lengths such as `91 c4 30 000102...`).
- Validation of the indexed schema (type ids and property names a reader can not use), the type ids in the body, timestamps, big integers (extension type -2), decimals and reserved extension types. Severity **Security vulnerability** (🛡): values in properties declared as `object` (a type id on a value that has no derived types or on a framework type, values of different kinds in one place), type names that could load assemblies and known gadget types.
- The objects pane opens by itself for data that looks like objects: a schema, type ids, or maps with the same names as keys (a list of records, as Python or JavaScript write them). Setting `lsmsgpack.showObjectsAt` (`certain`, `high` by default, `medium`, `low`), the tooltip of the Objects button tells why.
- AI agents (MCP): the extension registers the LsMsgPack MCP server with VS Code (chat agent mode) and lets it read MsgPack from the debugger: where the program is paused, the variables that hold bytes, and their bytes decoded into JSON with comments. Other agents (Claude Code...) find the window through a lock file in `~/.lsmsgpack/ide`. **MsgPack: Copy MCP Server Configuration...** copies their configuration (with the `lsmsgpack-mcp` .NET tool when it is installed: the path of the server that comes with the extension changes with every update). Settings `lsmsgpack.mcp.enabled` and `lsmsgpack.mcp.allowAnyExpression` (only variable and member paths by default). The extension starts when VS Code has started (`onStartupFinished`), so agents can reach the debugger without opening the explorer first.
