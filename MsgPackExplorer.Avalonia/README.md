# MsgPack Explorer

Explore and validate MsgPack data on Linux, macOS and Windows: open a file or paste bytes, and see every value with its offset, its bytes in a hex view, what is wrong or wasteful in the encoding, and the objects the data was written from. It reads any MsgPack, and it knows LsMsgPack's indexed schema, type ids, references, extensions, streams, SignalR captures and LZ4 compressed bodies.

![Screenshot of MsgPack Explorer](https://github.com/mlsomers/LsMsgPack/raw/HEAD/MsgPackExplorer.Avalonia/Screenshot.png "MsgPack Explorer")

## Install

Requires the **.NET runtime 8 or later**.

```bash
dotnet tool install -g LsMsgPack.Explorer      # the command is lsmsgpack-explorer
lsmsgpack-explorer                             # or: lsmsgpack-explorer data.msgpack
```

From source: `dotnet run --project MsgPackExplorer.Avalonia -c Release -- data.msgpack`.

## Opening data

- **File > Open** (Ctrl+O), a file on the command line, a file dropped on the window, or **File > Recent files**.
- **File > From clipboard** (Ctrl+V):
  - a file copied in a file manager;
  - bytes written as text: hex (`0x1a4f...`, `1A 4F`, `0x1a,0x4f`), base64 (also base64url and over several lines), decimal values (`26, 79` or an array copied from a debugger `[26, 79]`), or a Python bytes literal (`b'\x1aO'`);
  - the bytes of another application, when its clipboard format is named after MsgPack or is `application/octet-stream`.
- **File > Save** writes the bytes to a file, **Copy hex** and **Copy base64** put them on the clipboard as text (from a file: up to 64 MiB).

Files of any size open: a value larger than 16 MiB keeps its first and last bytes, and the hex view keeps at most 256 MiB of a file. The parts that are left out are a row of dots in the hex view.

## What it shows

- **The MsgPack tree**: every value with its type and encoding (fixstr, uint 32, ext 8...). Values read after an error are in italics.
- **Issues** below the tree: errors, and values that another encoding would have stored in fewer bytes. Click one to select its value and to read the whole message beside the list.
- **Properties** of the selected value, with the description of the selected property below them.
- **The hex view**: the type bytes in red, the length bytes in blue, the selected value on a green background. Click a byte (or its character) to select the value it belongs to.
- **Objects**, below: the objects the data was written from, rebuilt without your classes (type and property names from the indexed schema, type ids, references). Shown when the data looks like objects, or with **View > Objects**. Selecting an object selects its first value and all of its bytes, selecting a value selects its object, and a reference is a link to the value it refers to.

## Search

The search box (Ctrl+F) finds strings containing the text and values it converts to: numbers, true/false, null, Guids, dates and times. Enter or F3 goes to the next one, Shift+Enter or Shift+F3 to the previous one, **Aa** matches case. The count is position/found, and a third number counts the values beyond the display limit.

## Settings

| Setting | Where | What it does |
|---|---|---|
| Limit | toolbar | The number of values shown in the tree (more take longer to read). |
| Endianness | toolbar | MsgPack is big-endian; for debugging, the bytes of numbers can be read in another order. |
| Keep processing after errors | Tools | A best effort view of what follows an error (those values are not reliable). |
| LsMsgPack extensions | View | Reads extension type 1 as a decimal, 5 as a reference, 6 as a DateTime, and LsMsgPack's streams. Off: plain MsgPack, for data of writers that use these types for something else. |
| Objects | View | Shows or hides the objects of this data. |
| Theme | View | System (the light or dark preference of the desktop), Light or Dark. |

The settings, the recent files and the search's match case are kept in `~/.config/MsgPackExplorer/settings.json` (`%APPDATA%\MsgPackExplorer\settings.json` on Windows). **Help > About** shows the versions and where that file is.

## Keyboard

| Keys | |
|---|---|
| Ctrl+O | Open a file |
| Ctrl+V | Open the clipboard (in the search box: paste) |
| Ctrl+S | Save the bytes |
| Ctrl+F | Search |
| Enter, Shift+Enter | Next and previous found value (in the search box) |
| F3, Shift+F3 | Next and previous found value |
| Enter | Follow a reference (in the object properties) |
| F1 | This page |

On macOS, Cmd in place of Ctrl.

## The other explorers

The same explorer is also a [VS Code extension](https://github.com/mlsomers/LsMsgPack/blob/HEAD/LsMsgPackVsCode/README.md) (for variables of a program paused in the debugger, and `.msgpack` files) and a [Visual Studio debugger visualizer](https://marketplace.visualstudio.com/items?itemName=mlsomers.V2025102900). For AI agents and the command line there is the MCP server [`lsmsgpack-mcp`](https://github.com/mlsomers/LsMsgPack/blob/HEAD/LsMsgPackMcpServer/README.md). The serializers are on [GitHub](https://github.com/mlsomers/LsMsgPack).

Released under the Apache License 2.0.
