# MsgPack Explorer for Rider

The MsgPack Explorer in Rider (and the other JetBrains IDEs): read the bytes of a variable of the program you are debugging, open `.msgpack` or `.mpk` files, any other file with **Open in MsgPack Explorer**, bytes from the clipboard or selected text (hex, base64, delimited values), and see:

- the item tree with each value, its type and role (key/value),
- the hex view with the type bytes in red, the length bytes in blue and the selected item's bytes marked (click a byte to select its item); it fits its width: more groups of 8 bytes per row when wide, only the bytes in hex (without the offset and text) when narrow,
- the properties of the selected item,
- the issues of the encoding (and the bytes another encoding would have saved),
- the objects the data was written from: with the indexed schema or type ids of [LsMsgPack](https://github.com/mlsomers/LsMsgPack), or maps with names as keys,
- a search through the items' text.

It is the explorer of the [VS Code extension](https://github.com/mlsomers/LsMsgPack/blob/master/LsMsgPackVsCode/README.md) and of [`lsmsgpack-explorer`](https://github.com/mlsomers/LsMsgPack/blob/master/MsgPackExplorer.Avalonia/README.md), with the same backend. It runs on the .NET runtime Rider brings; in other JetBrains IDEs it needs .NET 8 or later (`dotnet` on the PATH, or set it in **Settings | Tools | MsgPack Explorer**).

## Use

- While debugging, right-click a `byte[]`, `Stream`, `List<byte>`, `Memory<byte>`, HTTP content or base64 string in the Variables or Watches: **View as MsgPack**. JavaScript (`Uint8Array`, `Buffer`, `ArrayBuffer`, typed arrays, arrays of numbers) and Python (`bytes`, `bytearray`, `memoryview`, `io.BytesIO`, lists of ints) are read in their own language; in other languages (Java, C++...) the elements the debugger shows for an array are read, which is slow for large values. Or right-click it in the editor (the selection, or the expression under the caret), or use **Tools | MsgPack Explorer | Inspect Expression...**. A seekable stream is put back at its position; a stream that cannot seek is only read after you confirm. At most 16 MiB are read (**Settings | Tools | MsgPack Explorer**).
- Open a `.msgpack` or `.mpk` file, or right-click any file in the Solution Explorer, project view or an editor tab: **Open in MsgPack Explorer**.
- **Tools | MsgPack Explorer**: **Open File...** and **Explore Bytes from Clipboard** (a copied file or path, or text holding bytes).
- Select text holding bytes in an editor (a hex dump in a log, a base64 string in a test), right-click: **Explore Selected Text as MsgPack**.

The toolbar has three menus and the search:

- **File**: **Open File...**, **Explore Bytes from Clipboard**, **Save As...**, **Copy as Hex**, **Copy as Base64**, **Read Again**, and **Show in Tool Window** or **Open in Editor**.
- **View**: the **Objects** pane, the display **Limit** (more items take longer), the **Endianness**, **Keep Processing after Errors** (a best-effort view after an error), **LsMsgPack Extensions** (off: plain MsgPack, for data of other writers that use extension types 1, 5 and 6 differently) and **Settings...**.
- **Help**: **Documentation** and **About MsgPack Explorer**.

Search with Enter/Shift+Enter or F3/Shift+F3 (**Match Case** is the toggle beside the search box); Ctrl+F goes to the search box. Data from the debugger, the clipboard and selections opens in the **MsgPack Explorer** tool window (dock it at a side or the bottom, or let it float: the toolbar wraps when it is narrow), files in an editor tab; **File** moves them between the two.

AI agents read MsgPack through the MCP server `lsmsgpack-mcp`, which comes with the plugin: it decodes data and files into JSON with comments, and reads the bytes of variables of the paused program through this IDE (only variable and member paths such as `buffer` or `this._payload` unless **Settings | Tools | MsgPack Explorer** allows any expression; a stream that cannot seek is only read after you confirm). **Tools | MsgPack Explorer | Copy MCP Server Configuration...** copies its configuration for Claude Code, for the JSON of Junie, the AI Assistant and other agents (`mcpServers`), or for VS Code and Visual Studio; with the .NET tool installed (`dotnet tool install -g LsMsgPack.Mcp`) the configuration uses it. See [MsgPack for AI agents](https://github.com/mlsomers/LsMsgPack/blob/master/LsMsgPackMcpServer/README.md).

Files are read by the backend itself (a file larger than memory works: values over 16 MiB keep only their ends, and the hex view shows at most 256 MiB of a file).

## Install

Not on the JetBrains Marketplace yet: build the plugin and install it with **Settings | Plugins | ⚙ | Install Plugin from Disk...**:

```bash
cd LsMsgPackRider
./gradlew buildPlugin    # build/distributions/lsmsgpack-explorer-<version>.zip
```

The build needs the .NET SDK (it publishes the backend and the MCP server) and a Java 25 JDK, such as the JetBrains Runtime of a Rider install (`JAVA_HOME=<rider>/jbr`). It builds against the Rider in `riderPath` of `gradle.properties`, or downloads Rider when there is none.
