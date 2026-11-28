using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using LsMsgPackInspector;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace MsgPackExplorerAvalonia
{
  /// <summary>
  /// The explorer: MsgPack tree, issues, property grid, hex view and objects of one payload, from the model of <see cref="InspectorDocument"/>.
  /// </summary>
  public partial class ExplorerWindow : Window
  {
    private static readonly FontFamily Mono = new FontFamily("monospace");

    // What a byte of the hex view is (the VS Code explorer's classes): content, the type of a value (also the escapes of values of unknown length), a length, not part of the data
    private const byte RoleType = 1;
    private const byte RoleLength = 2;
    private const byte RoleOutside = 3;

    private readonly InspectorDocument _document = new InspectorDocument();
    private byte[] _bytes; // the data when it is in memory (clipboard, a file without a path), null for a file
    private string _path; // the file the data is read from (InspectorDocument.LoadFile: not all of it in memory)
    private string _source; // where the data came from: the path, or "Clipboard"
    private long _length; // of the data
    private LoadResult _model = new LoadResult();
    private byte[] _hexBytes = new byte[0]; // what the hex view shows: the data without the skipped parts
    private HexLayout _layout = new HexLayout(0, null);
    private byte[] _roles = new byte[0]; // per byte of _hexBytes
    private long _selectionStart = -1; // offsets in the data
    private long _selectionEnd = -1;
    private int _selectionStartIndex = -1; // the same in _hexBytes
    private int _selectionEndIndex = -1;
    private readonly SemaphoreSlim _documentGate = new SemaphoreSlim(1, 1); // reading and searching use the document on the thread pool, one at a time
    private bool _syncing; // an item selected for the selected object: the object stays selected
    private bool _hexClicked; // an item selected by a click in the hex view: the view stays where it is
    private readonly HashSet<TextBlock> _hexRows = new HashSet<TextBlock>(); // the realized lines of the hex view, updated in place

    private readonly FlatTree _tree = new FlatTree();
    private readonly PropertyGrid _props = new PropertyGrid();
    private readonly ListBox _issues = new ListBox();
    private readonly SelectableTextBlock _issueDetails = new SelectableTextBlock() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(6, 4) };
    private readonly ListBox _hex = new ListBox();
    private readonly TextBlock _status = new TextBlock() { Margin = new Thickness(6, 2) };
    private readonly Grid _body;

    public ExplorerWindow(string path)
    {
      Title = "MsgPack Explorer";
      Width = 1400;
      Height = 900;
      FontSize = 13;
      using (Stream icon = typeof(ExplorerWindow).Assembly.GetManifestResourceStream("Explore.ico"))
        Icon = new WindowIcon(icon);

      _tree.Selected += OnItemSelected;
      _props.LinkClicked += (id) => _tree.Select(id, true);
      _issues.ItemTemplate = RowTemplate<IssueModel>((issue) =>
      {
        TextBlock row = new TextBlock()
        {
          Text = string.Concat(SeveritySymbol(issue.Severity), " ", issue.Bytes.ToString(), "  ", issue.Message.Replace("\r\n", " ").Replace('\n', ' ')), // one row per issue
          TextTrimming = TextTrimming.CharacterEllipsis
        };
        ToolTip.SetTip(row, issue.Message); // the whole message
        return row;
      });
      _issues.SelectionChanged += (s, e) =>
      {
        IssueModel issue = _issues.SelectedItem as IssueModel;
        ShowIssueDetails(issue);
        if (issue != null && issue.Item >= 0)
          _tree.Select(issue.Item, true);
      };
      _hex.ItemTemplate = RowTemplate<HexLine>(CreateHexRow);
      _hex.FontFamily = Mono;

      Menu menu = new Menu()
      {
        ItemsSource = new[] { CreateFileMenu(), CreateViewMenu(), CreateToolsMenu(), CreateHelpMenu() }
      };
      StackPanel toolbar = new StackPanel() { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(4, 2) };
      toolbar.Children.Add(menu);
      AddSettingsTo(toolbar);
      toolbar.Children.Add(new Border() { Width = 12 });
      AddSearchTo(toolbar);

      // The issues with the whole message of the selected one beside them (as the VS Code explorer)
      Grid issues = Split(_issues, new ScrollViewer() { Content = _issueDetails, Background = Palette.Panel }, false, 3, 2);
      Grid left = Split(_tree.List, issues, true, 3, 1);
      Grid right = Split(_props.View, _hex, true, 1, 1);
      Grid main = Split(left, right, false, 1, 1);
      // The objects below, hidden when the data is not shown as objects
      _body = Split(main, CreateObjectsPane(), true, 2, 1);
      ShowObjectsPane(false);

      DockPanel root = new DockPanel();
      DockPanel.SetDock(toolbar, Dock.Top);
      DockPanel.SetDock(_status, Dock.Bottom);
      root.Children.Add(toolbar);
      root.Children.Add(_status);
      root.Children.Add(_body);
      Content = root;

      RequestTheme();
      Avalonia.Application.Current.ActualThemeVariantChanged += (s, e) => ApplyTheme(); // System: the desktop switched
      SetupDrop();
      UpdateFileMenu();
      // Messages need a window to belong to, so the file of the command line is read when it is shown
      if (path != null)
        Opened += (s, e) => Run(() => LoadFileAsync(path));
      else
        _status.Text = "Open a file (Ctrl+O), drop one here, or paste bytes as hex or base64 (Ctrl+V).";
    }

    /// <summary>
    /// Reads the data with the settings on the thread pool (a large payload takes a while), then shows it.
    /// Another load or a search meanwhile waits for it.
    /// </summary>
    /// <param name="bytes">The data, or null to read the file</param>
    /// <param name="path">The file, read without having all of it in memory (it may be larger than an array can hold)</param>
    /// <param name="keepSelection">The same data with other settings: select the item at the same offset again, and keep showing or hiding the objects</param>
    public async Task LoadAsync(byte[] bytes, string path, string source, bool keepSelection = false)
    {
      await _documentGate.WaitAsync();
      try
      {
        int selected = keepSelection ? _tree.SelectedId : -1;
        ItemModel before = selected >= 0 && selected < _model.Items.Count ? _model.Items[selected] : null;
        if (!keepSelection)
          _objectsMode = ObjectsMode.Auto; // new data: the objects are shown when it was likely written from objects
        InspectorSettings settings = _settings.ToInspectorSettings();
        settings.Objects = _objectsMode;
        _status.Text = path is null ? string.Concat("Reading ", bytes.Length.ToString(), " bytes...") : string.Concat("Reading ", path, "...");
        LoadResult model = await Task.Run(() => path is null ? _document.Load(bytes, settings) : _document.LoadFile(path, settings));
        Show(bytes, path, model, source);
        if (before != null)
          _tree.Select(FindItem(before), true);
      }
      finally
      {
        _documentGate.Release();
      }
    }

    /// <summary>
    /// The item read again from the same bytes: the same offset and kind, or else the first one at the offset (other settings can read other values there).
    /// </summary>
    private int FindItem(ItemModel before)
    {
      int sameOffset = -1;
      for (int i = 0; i < _model.Items.Count; i++)
      {
        ItemModel item = _model.Items[i];
        if (item.Offset != before.Offset)
          continue;
        if (string.Equals(item.Kind, before.Kind, StringComparison.Ordinal) && string.Equals(item.Role, before.Role, StringComparison.Ordinal))
          return i;
        if (sameOffset < 0)
          sameOffset = i;
      }
      return sameOffset;
    }

    private void Show(byte[] bytes, string path, LoadResult model, string source)
    {
      _bytes = bytes;
      _path = path;
      _model = model;
      _source = source;
      _length = model.Length;
      // The hex view: all the data, or without the middle of values too large for practical debugging and what of a file is beyond what is kept
      _hexBytes = model.HexBytes ?? bytes ?? new byte[0];
      _layout = new HexLayout(_hexBytes.Length, model.Skipped);
      int count = _model.Items.Count;
      MarkRoles();
      List<TreeNode> nodes = new List<TreeNode>(count);
      for (int i = 0; i < count; i++)
      {
        ItemModel item = _model.Items[i];
        nodes.Add(new TreeNode() { Id = item.Id, Parent = item.Parent, Kind = item.Kind, Text = item.Text, Guess = item.Guess, Tip = ItemTip(item) });
      }

      _issues.ItemsSource = _model.Issues;
      ShowIssueDetails(null);
      _tree.SetNodes(nodes, _model.Truncated ? LimitText() : null);
      ShowObjects(_model.Objects);
      _selectionStart = _selectionEnd = -1;
      _selectionStartIndex = _selectionEndIndex = -1;
      _hex.ItemsSource = new HexRows(_layout.Rows);
      _props.Show(null);
      Title = string.Concat("MsgPack Explorer - ", Path.GetFileName(source));
      _status.Text = _model.Error is null
        ? string.Concat(_length.ToString(), " bytes, ", count.ToString(), " items   ", source)
        : string.Concat("The data could not be read: ", _model.Error, " (Tools > Keep processing after errors shows what can be read)   ", source);
      UpdateFileMenu();
      ResetSearch();
      if (count > 0)
        _tree.Select(0, true);
    }

    private string LimitText()
    {
      return string.Concat("Limit of ", _model.DisplayLimit.ToString(), " displayed items reached (see Limit in the toolbar)...");
    }

    private static string ItemTip(ItemModel item)
    {
      StringBuilder tip = new StringBuilder(item.Text);
      tip.Append("\nOffset ").Append(item.Offset).Append(" (0x").Append(item.Offset.ToString("X")).Append("), ").Append(item.Length).Append(" bytes");
      if (item.Truncated)
        tip.Append("\nToo large for practical debugging: only its first and last bytes or characters are kept.");
      if (item.Guess)
        tip.Append("\nAfter an error: may not be read correctly.");
      if (item.Schema)
        tip.Append("\nPart of the indexed schema.");
      return tip.ToString();
    }

    /// <summary>
    /// A row template. A ListBox builds it with null too, when it clears a container for other items.
    /// </summary>
    internal static FuncDataTemplate<T> RowTemplate<T>(Func<T, Control> build) where T : class
    {
      return new FuncDataTemplate<T>((item, _) => item is null ? new Panel() : build(item), false);
    }

    private static Grid Split(Control first, Control second, bool vertical, int firstStar, int secondStar)
    {
      Grid grid = new Grid();
      GridSplitter splitter = new GridSplitter() { Background = Palette.Splitter };
      string sizes = string.Concat(firstStar.ToString(), "*,4,", secondStar.ToString(), "*");
      if (vertical)
      {
        grid.RowDefinitions = new RowDefinitions(sizes);
        Grid.SetRow(splitter, 1);
        Grid.SetRow(second, 2);
      }
      else
      {
        grid.ColumnDefinitions = new ColumnDefinitions(sizes);
        Grid.SetColumn(splitter, 1);
        Grid.SetColumn(second, 2);
      }
      grid.Children.Add(first);
      grid.Children.Add(splitter);
      grid.Children.Add(second);
      return grid;
    }

    /// <summary>
    /// A pane with a small caption above it (to tell the objects from the MsgPack items).
    /// </summary>
    private static DockPanel Captioned(string caption, Control content)
    {
      DockPanel panel = new DockPanel();
      TextBlock label = new TextBlock() { Text = caption.ToUpperInvariant(), FontSize = 11, Foreground = Palette.Caption, Margin = new Thickness(6, 2) };
      DockPanel.SetDock(label, Dock.Top);
      panel.Children.Add(label);
      panel.Children.Add(content);
      return panel;
    }

    private void ShowIssueDetails(IssueModel issue)
    {
      if (issue is null)
      {
        _issueDetails.Inlines = null;
        _issueDetails.Text = _model.Issues.Count == 0 ? string.Empty : string.Concat(_model.Issues.Count.ToString(), _model.Issues.Count == 1 ? " issue" : " issues", ": select one to read all of it.");
        return;
      }
      InlineCollection inlines = new InlineCollection();
      inlines.Add(new Run(string.Concat(SeveritySymbol(issue.Severity), " ", SeverityName(issue.Severity))) { FontWeight = FontWeight.Bold });
      if (issue.Bytes > 0)
        inlines.Add(new Run(string.Concat("   ", issue.Bytes.ToString(), issue.Bytes == 1 ? " byte" : " bytes", " another encoding would have saved")) { Foreground = Palette.Caption });
      inlines.Add(new LineBreak());
      inlines.Add(new Run(issue.Message));
      _issueDetails.Inlines = inlines;
    }

    private static string SeverityName(string severity)
    {
      switch (severity)
      {
        case "ReadAbortError": return "Reading stopped here";
        case "SecurityVulnerability": return "Security vulnerability";
        default: return severity;
      }
    }

    /// <summary>
    /// The symbol of an issue's severity (<see cref="IssueModel.Severity"/>, the names of LsMsgPackDebug's ValidationSeverity), as the VS Code explorer shows them.
    /// </summary>
    private static string SeveritySymbol(string severity)
    {
      switch (severity)
      {
        case "Error": return "\u2716";
        case "Warning": return "\u26A0";
        case "Comment": return "\u2139";
        case "ReadAbortError": return "\u26D4";
        case "SecurityVulnerability": return "\U0001F6E1";
        default: return "\u2022";
      }
    }

    // ---------------------------------------------------------------- Selection, property grids

    /// <param name="id">-1: the row of the limit</param>
    private void OnItemSelected(int id)
    {
      if (id < 0 || id >= _model.Items.Count)
      {
        _props.ShowMessage("More items are not shown, choose a higher limit.");
        SetHexSelection(-1, -1, false);
        return;
      }
      ItemModel item = _model.Items[id];
      _props.Show(item.Props);
      SetHexSelection(item.Offset, item.Offset + item.Length, !_hexClicked);
      _status.Text = string.Concat("Offset: ", item.Offset.ToString(), " (0x", item.Offset.ToString("X"), ")   ", _length.ToString(), " bytes, ", _model.Items.Count.ToString(), " items   ", _source);
      if (!_syncing)
        SelectObjectFor(id);
    }

    // ---------------------------------------------------------------- Hex view

    /// <summary>
    /// The role of each byte of the hex view (as the VS Code explorer): outside the root not part of the data, the type bytes of each item followed by its length bytes, the end of a value of unknown length.
    /// Forwards: an item inside another one wins where they overlap.
    /// </summary>
    private void MarkRoles()
    {
      int length = _hexBytes.Length;
      _roles = new byte[length];
      List<ItemModel> items = _model.Items;
      if (items.Count == 0)
        return;
      ItemModel root = items[0];
      Array.Fill(_roles, RoleOutside);
      int rootStart = _layout.ToIndex(Math.Max(0, root.Offset));
      int rootEnd = _layout.ToIndex(root.Offset + Math.Max(root.Length, 0));
      Array.Clear(_roles, rootStart, rootEnd - rootStart);
      for (int i = 0; i < items.Count; i++)
      {
        ItemModel item = items[i];
        int index = _layout.ToIndex(item.Offset);
        if (item.TypeBytes > 0 && item.Offset >= 0 && index < length)
        {
          for (int t = 0; t < item.TypeBytes && index < length; t++)
            _roles[index++] = RoleType;
          for (int t = 0; t < item.LengthBytes && index < length; t++)
            _roles[index++] = RoleLength;
        }
        if (item.EndBytes > 0)
        {
          int end = _layout.ToIndex(item.Offset + item.Length);
          for (int t = Math.Max(0, end - item.EndBytes); t < end && t < length; t++)
            _roles[t] = RoleType;
        }
      }
    }

    /// <summary>
    /// Marks bytes in the hex view (an item, or all the bytes of an object: offsets in the data, -1 for none) on the rows shown, and scrolls to the first one.
    /// </summary>
    private void SetHexSelection(long start, long end, bool scroll)
    {
      _selectionStart = start;
      _selectionEnd = end;
      _selectionStartIndex = start < 0 ? -1 : _layout.ToIndex(start);
      _selectionEndIndex = start < 0 ? -1 : _layout.ToIndex(end);
      foreach (TextBlock row in _hexRows)
        FillHexRow(row);
      if (scroll && start >= 0 && _layout.Rows > 0)
        _hex.ScrollIntoView(_layout.RowOf(_selectionStartIndex));
    }

    private Control CreateHexRow(HexLine line)
    {
      TextBlock text = new TextBlock() { Tag = line, Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand) };
      FillHexRow(text);
      // Only the rows on screen are updated when the selection changes
      text.AttachedToVisualTree += (s, e) => _hexRows.Add(text);
      text.DetachedFromVisualTree += (s, e) => _hexRows.Remove(text);
      text.PointerPressed += OnHexPressed;
      return text;
    }

    /// <summary>
    /// The text of a row: the offset, 16 bytes in hex (type bytes red, length bytes blue, bytes outside the data gray, the selection green) and the same bytes as text;
    /// or a row of dots for a part that is not in memory. <see cref="HexLine.CharOffsets"/> remembers which byte each character shows, for a click.
    /// </summary>
    private void FillHexRow(TextBlock text)
    {
      HexLine line = (HexLine)text.Tag;
      (int skip, int start, int count) = _layout.Row(line.Index);
      int digits = Math.Max(4, Math.Max(0, _length - 1).ToString("X").Length);
      InlineCollection inlines = new InlineCollection();
      List<long> charOffsets = new List<long>(80);
      if (skip >= 0)
      {
        LsMsgPackDebug.SkippedRange skipped = _layout.Skipped(skip);
        string label = skipped.Offset.ToString("X" + digits.ToString()) + "  ";
        inlines.Add(new Run(label) { Foreground = Palette.HexOffset });
        AddChars(charOffsets, label.Length, -1);
        string dots = string.Concat("... ", skipped.Length.ToString("N0"), " bytes ...");
        inlines.Add(new Run(dots) { Foreground = Palette.HexOffset, Background = skipped.Offset >= _selectionStart && skipped.Offset < _selectionEnd ? Palette.Selection : null });
        AddChars(charOffsets, dots.Length, skipped.Offset);
        ToolTip.SetTip(text, "These bytes are not in memory: too large for practical debugging (or beyond the 256 MiB of a file that are kept).");
      }
      else
      {
        string offset = _layout.ToOffset(start).ToString("X" + digits.ToString()) + "  "; // the bytes of a row follow each other in the data
        inlines.Add(new Run(offset) { Foreground = Palette.HexOffset });
        AddChars(charOffsets, offset.Length, -1);
        StringBuilder ascii = new StringBuilder(16);
        for (int i = 0; i < 16; i++)
        {
          if (i >= count)
          {
            string blank = i == 7 ? "    " : "   "; // keeps the text column in place
            inlines.Add(new Run(blank));
            AddChars(charOffsets, blank.Length, -1);
            continue;
          }
          int index = start + i;
          string hex = _hexBytes[index].ToString("X2");
          string gap = i == 7 ? "  " : " ";
          Run run = new Run(hex);
          byte role = _roles[index];
          if (role == RoleType)
            run.Foreground = Palette.TypeByte;
          else if (role == RoleLength)
            run.Foreground = Palette.LengthByte;
          else if (role == RoleOutside)
            run.Foreground = Palette.HexOffset;
          if (index >= _selectionStartIndex && index < _selectionEndIndex)
            run.Background = Palette.Selection;
          inlines.Add(run);
          inlines.Add(new Run(gap) { Background = index >= _selectionStartIndex && index + 1 < _selectionEndIndex && i != 15 && i + 1 < count ? Palette.Selection : null }); // between two selected bytes
          long byteOffset = _layout.ToOffset(index);
          AddChars(charOffsets, hex.Length, byteOffset);
          AddChars(charOffsets, gap.Length, -1);
          byte c = _hexBytes[index];
          ascii.Append(c >= 32 && c < 127 ? (char)c : '.');
        }
        inlines.Add(new Run("  "));
        AddChars(charOffsets, 2, -1);
        inlines.Add(new Run(ascii.ToString()) { Foreground = Palette.HexText });
        for (int i = 0; i < ascii.Length; i++)
          charOffsets.Add(_layout.ToOffset(start + i));
        ToolTip.SetTip(text, null);
      }
      line.CharOffsets = charOffsets.ToArray();
      text.Inlines = inlines;
    }

    private static void AddChars(List<long> charOffsets, int count, long offset)
    {
      for (int i = 0; i < count; i++)
        charOffsets.Add(offset);
    }

    /// <summary>
    /// A click on a byte (in hex or as text) or on a part that is not in memory selects the item it belongs to.
    /// </summary>
    private void OnHexPressed(object sender, Avalonia.Input.PointerPressedEventArgs e)
    {
      TextBlock text = (TextBlock)sender;
      HexLine line = (HexLine)text.Tag;
      TextHitTestResult hit = text.TextLayout.HitTestPoint(e.GetPosition(text));
      int position = hit.TextPosition;
      if (!hit.IsInside || line.CharOffsets is null || position < 0 || position >= line.CharOffsets.Length || line.CharOffsets[position] < 0)
        return;
      int id = ItemAt(line.CharOffsets[position]);
      if (id < 0)
        return;
      e.Handled = true; // not a selection of the row
      _hexClicked = true;
      try
      {
        _tree.Select(id, true);
      }
      finally
      {
        _hexClicked = false;
      }
    }

    /// <summary>
    /// The item a byte belongs to: the last item in the order of the tree that holds it (the innermost), the root for a byte of none.
    /// </summary>
    private int ItemAt(long offset)
    {
      for (int i = _model.Items.Count - 1; i >= 0; i--)
      {
        ItemModel item = _model.Items[i];
        if (item.Offset <= offset && (item.Offset + item.Length > offset || i == 0))
          return i;
      }
      return -1;
    }
  }
}
