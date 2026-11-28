using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;
using LsMsgPackInspector;
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

namespace MsgPackExplorerAvalonia
{
  // Where the bytes come from (a file, a dropped file, the clipboard) and where they go (save, copy as hex or base64)
  public partial class ExplorerWindow
  {
    /// <summary>
    /// A file without a path (sandboxed, remote) is copied into memory: up to this. Files with a path are read by <see cref="InspectorDocument.LoadFile"/>, any size.
    /// </summary>
    private const long MaxStreamBytes = 256 * 1024 * 1024;

    /// <summary>
    /// The most that is copied to the clipboard as text (hex takes 3 characters per byte).
    /// </summary>
    private const long MaxCopyBytes = 64 * 1024 * 1024;

    private static readonly FilePickerFileType MsgPackFiles = new FilePickerFileType("MsgPack")
    {
      Patterns = new[] { "*.msgpack", "*.MsgPack", "*.mpk", "*.mp" },
      MimeTypes = new[] { "application/msgpack", "application/x-msgpack", "application/vnd.msgpack" }
    };

    private MenuItem _saveItem;
    private MenuItem _copyHexItem;
    private MenuItem _copyBase64Item;

    private MenuItem CreateFileMenu()
    {
      KeyModifiers command = CommandModifiers();
      MenuItem open = new MenuItem() { Header = "_Open...", InputGesture = new KeyGesture(Key.O, command) };
      open.Click += (s, e) => Run(OpenAsync);
      MenuItem clipboard = new MenuItem() { Header = "From _clipboard", InputGesture = new KeyGesture(Key.V, command) };
      clipboard.Click += (s, e) => Run(FromClipboardAsync);
      _saveItem = new MenuItem() { Header = "_Save...", InputGesture = new KeyGesture(Key.S, command) };
      _saveItem.Click += (s, e) => Run(SaveAsync);
      _copyHexItem = new MenuItem() { Header = "Copy _hex" };
      ToolTip.SetTip(_copyHexItem, "Copy the bytes to the clipboard as hex");
      _copyHexItem.Click += (s, e) => Run(async () => await CopyAsync(ByteText.ToHex(await BytesToCopyAsync())));
      _copyBase64Item = new MenuItem() { Header = "Copy _base64" };
      ToolTip.SetTip(_copyBase64Item, "Copy the bytes to the clipboard as base64");
      _copyBase64Item.Click += (s, e) => Run(async () => await CopyAsync(Convert.ToBase64String(await BytesToCopyAsync())));
      MenuItem exit = new MenuItem() { Header = "E_xit" };
      exit.Click += (s, e) => Close();
      return new MenuItem()
      {
        Header = "_File",
        ItemsSource = new Control[] { open, CreateRecentMenu(), clipboard, new Separator(), _saveItem, _copyHexItem, _copyBase64Item, new Separator(), exit }
      };
    }

    private void UpdateFileMenu()
    {
      bool hasData = _path != null || _bytes != null && _bytes.Length > 0;
      _saveItem.IsEnabled = hasData;
      _copyHexItem.IsEnabled = hasData;
      _copyBase64Item.IsEnabled = hasData;
    }

    /// <summary>
    /// Ctrl (Cmd on macOS) as the platform uses it for commands.
    /// </summary>
    private KeyModifiers CommandModifiers()
    {
      return Application.Current?.PlatformSettings?.HotkeyConfiguration.CommandModifiers ?? KeyModifiers.Control;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
      base.OnKeyDown(e);
      if (e.Handled)
        return;
      if (HandleSearchKey(e))
      {
        e.Handled = true;
        return;
      }
      if (e.Key == Key.F1 && e.KeyModifiers == KeyModifiers.None)
      {
        Run(() => AboutDialog.OpenUrlAsync(this, AboutDialog.DocumentationUrl));
        e.Handled = true;
        return;
      }
      if (e.KeyModifiers != CommandModifiers())
        return;
      // Ctrl+V in the search box pastes text there (also when the clipboard holds no text); Ctrl+O and Ctrl+S work there too
      if (e.Key == Key.V && e.Source is TextBox)
        return;
      switch (e.Key)
      {
        case Key.O:
          Run(OpenAsync);
          e.Handled = true;
          break;
        case Key.V:
          Run(FromClipboardAsync);
          e.Handled = true;
          break;
        case Key.S:
          if (_path != null || _bytes != null && _bytes.Length > 0)
            Run(SaveAsync);
          e.Handled = true;
          break;
      }
    }

    /// <summary>
    /// Runs a command of the UI: its errors become a message instead of ending the application.
    /// </summary>
    private async void Run(Func<Task> command)
    {
      try
      {
        await command();
      }
      catch (Exception ex)
      {
        Console.Error.WriteLine(ex.ToString()); // the stack trace for a bug report
        await MessageDialog.ShowAsync(this, "MsgPack Explorer", ex.Message);
      }
    }

    // ---------------------------------------------------------------- Files

    private async Task OpenAsync()
    {
      IReadOnlyList<IStorageFile> files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions()
      {
        Title = "Open MsgPack data",
        AllowMultiple = false,
        FileTypeFilter = new[] { MsgPackFiles, FilePickerFileTypes.All }
      });
      if (files.Count > 0)
        await LoadStorageFileAsync(files[0]);
    }

    /// <summary>
    /// A file of the picker, the clipboard or a drop: by its path, or as a stream when it has none (a sandboxed or remote file).
    /// </summary>
    private async Task LoadStorageFileAsync(IStorageItem item)
    {
      string path = item.TryGetLocalPath();
      if (path != null)
      {
        await LoadFileAsync(path);
        return;
      }
      if (!(item is IStorageFile file))
        throw new InvalidOperationException(string.Concat(item.Name, " is not a file."));
      using (Stream stream = await file.OpenReadAsync())
      using (MemoryStream memory = new MemoryStream())
      {
        await stream.CopyToAsync(memory);
        if (memory.Length > MaxStreamBytes)
          throw new NotSupportedException(string.Concat(item.Name, " has ", memory.Length.ToString("N0"), " bytes: a file without a local path is read into memory, up to ", (MaxStreamBytes / (1024 * 1024)).ToString(), " MiB."));
        await LoadAsync(memory.ToArray(), null, item.Name);
      }
    }

    /// <summary>
    /// Read by the document as a stream (<see cref="InspectorDocument.LoadFile"/>): a file larger than an array can hold works too,
    /// the hex view keeps at most 256 MiB of it and leaves out the middle of values too large for practical debugging.
    /// </summary>
    private async Task LoadFileAsync(string path)
    {
      if (Directory.Exists(path))
        throw new InvalidOperationException(string.Concat(path, " is a folder."));
      if (!File.Exists(path))
        throw new FileNotFoundException(string.Concat(path, " does not exist (any more)."), path);
      await LoadAsync(null, path, path);
      RememberRecentFile(path);
    }

    private void SetupDrop()
    {
      DragDrop.SetAllowDrop(this, true);
      AddHandler(DragDrop.DragOverEvent, (s, e) =>
      {
        e.DragEffects = e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None;
      });
      AddHandler(DragDrop.DropEvent, (s, e) =>
      {
        IStorageItem item = e.DataTransfer.TryGetFile();
        if (item != null)
          Run(() => LoadStorageFileAsync(item));
      });
    }

    private async Task SaveAsync()
    {
      string name = _path != null ? Path.GetFileName(_path) : "data.msgpack";
      IStorageFile file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions()
      {
        Title = "Save the bytes",
        SuggestedFileName = name,
        DefaultExtension = "msgpack",
        FileTypeChoices = new[] { MsgPackFiles, FilePickerFileTypes.All },
        ShowOverwritePrompt = true
      });
      if (file is null)
        return;
      using (Stream stream = await file.OpenWriteAsync())
      {
        if (_bytes != null)
        {
          await stream.WriteAsync(_bytes, 0, _bytes.Length);
        }
        else
        {
          using (FileStream source = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 81920, true))
            await source.CopyToAsync(stream);
        }
      }
    }

    /// <summary>
    /// The data for Copy hex and Copy base64: in memory, or read from the file when it is not too large for the clipboard.
    /// </summary>
    private async Task<byte[]> BytesToCopyAsync()
    {
      if (_bytes != null)
        return _bytes;
      long length = new FileInfo(_path).Length;
      if (length > MaxCopyBytes)
        throw new NotSupportedException(string.Concat("This file of ", length.ToString("N0"), " bytes is too large for the clipboard (up to ", (MaxCopyBytes / (1024 * 1024)).ToString(), " MiB)."));
      return await File.ReadAllBytesAsync(_path);
    }

    // ---------------------------------------------------------------- Clipboard

    /// <summary>
    /// A copied file (from a file manager), bytes written as text (<see cref="ByteText"/>), or binary MsgPack data of another application.
    /// </summary>
    private async Task FromClipboardAsync()
    {
      IClipboard clipboard = Clipboard;
      if (clipboard is null)
        throw new NotSupportedException("There is no clipboard.");

      // First: a file manager also puts the path or uri of a copied file on the clipboard as text
      IStorageItem file = await clipboard.TryGetFileAsync();
      if (file != null)
      {
        await LoadStorageFileAsync(file);
        return;
      }

      string text = await clipboard.TryGetTextAsync();
      if (!string.IsNullOrWhiteSpace(text))
      {
        byte[] bytes;
        try
        {
          bytes = ByteText.Parse(text);
        }
        catch (FormatException ex)
        {
          throw new FormatException(string.Concat("The text on the clipboard could not be read as bytes:\n", ex.Message), ex);
        }
        await LoadAsync(bytes, null, "Clipboard");
        return;
      }

      IReadOnlyList<DataFormat> formats = await clipboard.GetDataFormatsAsync();
      for (int i = 0; i < formats.Count; i++)
      {
        string identifier = formats[i].Identifier;
        if (identifier.Contains("msgpack", StringComparison.OrdinalIgnoreCase) || string.Equals(identifier, "application/octet-stream", StringComparison.OrdinalIgnoreCase))
        {
          byte[] bytes = await clipboard.TryGetValueAsync(DataFormat.CreateBytesPlatformFormat(identifier));
          if (bytes != null)
          {
            await LoadAsync(bytes, null, "Clipboard");
            return;
          }
        }
      }
      throw new FormatException(string.Concat("The clipboard holds no file, text or MsgPack data.\n", ByteText.SupportedFormats));
    }

    private async Task CopyAsync(string text)
    {
      IClipboard clipboard = Clipboard;
      if (clipboard is null)
        throw new NotSupportedException("There is no clipboard.");
      await clipboard.SetTextAsync(text);
      _status.Text = string.Concat("Copied ", _length.ToString(), " bytes.");
    }
  }
}
