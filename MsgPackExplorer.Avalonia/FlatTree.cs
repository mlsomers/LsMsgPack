using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using System;
using System.Collections.Generic;

namespace MsgPackExplorerAvalonia
{
  /// <summary>
  /// A node of a <see cref="FlatTree"/>: an item of the MsgPack tree or an object. Ids are the indexes in the list of nodes, the parent of the root is -1.
  /// </summary>
  public class TreeNode
  {
    public int Id;
    public int Parent;

    /// <summary>
    /// The badge (see <see cref="FlatTree.Badge"/>).
    /// </summary>
    public string Kind;
    public string Text;

    /// <summary>
    /// Shown in italics: read after an error, or a type inferred from the shape of the data.
    /// </summary>
    public bool Guess;

    /// <summary>
    /// Shown in red.
    /// </summary>
    public bool Error;
    public string Tip;
  }

  /// <summary>
  /// A visible row: the tree is a flat list of the expanded nodes.
  /// </summary>
  public class TreeRow
  {
    public TreeNode Node;
    public int Depth;
    public bool HasChildren;
    public bool Expanded;
  }

  /// <summary>
  /// A tree as a virtualized ListBox of the visible rows (Avalonia's TreeView creates a control per node), with a row at the end when the nodes are truncated.
  /// </summary>
  public class FlatTree
  {
    private List<TreeNode> _nodes = new List<TreeNode>();
    private List<int>[] _children = new List<int>[0];
    private bool[] _expanded = new bool[0];
    private TreeNode _limit;
    private bool _silent; // a selection made by code that is not reported

    public FlatTree()
    {
      List = new ListBox() { ItemTemplate = ExplorerWindow.RowTemplate<TreeRow>(CreateRow) };
      List.SelectionChanged += (s, e) =>
      {
        if (!_silent && List.SelectedItem is TreeRow row)
          Selected?.Invoke(row.Node.Id);
      };
      List.DoubleTapped += (s, e) =>
      {
        if (List.SelectedItem is TreeRow row && row.HasChildren)
          Toggle(row.Node.Id);
      };
    }

    public ListBox List { get; }

    /// <summary>
    /// A row was selected by the user (or by <see cref="Select"/> with report): the id of its node, -1 for the row of the limit.
    /// </summary>
    public event Action<int> Selected;

    /// <summary>
    /// The id of the selected node, -1 for none or the row of the limit.
    /// </summary>
    public int SelectedId
    {
      get { return List.SelectedItem is TreeRow row ? row.Node.Id : -1; }
    }

    /// <summary>
    /// Shows other nodes, the root expanded, nothing selected.
    /// </summary>
    /// <param name="limitText">The text of a last row, below the root: more nodes than shown (null for none)</param>
    public void SetNodes(List<TreeNode> nodes, string limitText)
    {
      _nodes = nodes;
      int count = nodes.Count;
      _children = new List<int>[count];
      _expanded = new bool[count];
      for (int i = 0; i < count; i++)
      {
        _children[i] = new List<int>();
        _expanded[i] = i == 0;
      }
      for (int i = 0; i < count; i++)
      {
        int parent = nodes[i].Parent;
        if (parent >= 0)
          _children[parent].Add(i);
      }
      _limit = limitText is null ? null : new TreeNode() { Id = -1, Parent = 0, Kind = "limit", Text = limitText };
      ShowRows();
    }

    /// <summary>
    /// Selects a node, its parents are expanded.
    /// </summary>
    /// <param name="report">Raise <see cref="Selected"/></param>
    public void Select(int id, bool report)
    {
      if (id < 0 || id >= _nodes.Count)
        return;
      bool expanded = false;
      for (int parent = _nodes[id].Parent; parent >= 0; parent = _nodes[parent].Parent)
      {
        if (!_expanded[parent])
        {
          _expanded[parent] = true;
          expanded = true;
        }
      }
      if (expanded)
        ShowRows();
      SelectRow(id, report);
    }

    private void ShowRows()
    {
      List<TreeRow> rows = new List<TreeRow>();
      if (_nodes.Count > 0)
      {
        AddRows(rows, 0, 0);
        if (_limit != null && _expanded[0])
          rows.Add(new TreeRow() { Node = _limit, Depth = 1 });
      }
      bool silent = _silent;
      _silent = true; // replacing the rows clears the selection
      try
      {
        List.ItemsSource = rows;
      }
      finally
      {
        _silent = silent;
      }
    }

    private void AddRows(List<TreeRow> rows, int id, int depth)
    {
      TreeRow row = new TreeRow() { Node = _nodes[id], Depth = depth, HasChildren = _children[id].Count > 0, Expanded = _expanded[id] };
      rows.Add(row);
      if (!row.Expanded)
        return;
      List<int> children = _children[id];
      for (int i = 0; i < children.Count; i++)
        AddRows(rows, children[i], depth + 1);
    }

    private void Toggle(int id)
    {
      if (id < 0)
        return;
      _expanded[id] = !_expanded[id];
      ShowRows();
      SelectRow(id, false); // the same node as before
    }

    private void SelectRow(int id, bool report)
    {
      List<TreeRow> rows = (List<TreeRow>)List.ItemsSource;
      for (int i = 0; i < rows.Count; i++)
      {
        if (rows[i].Node.Id != id)
          continue;
        bool silent = _silent;
        _silent = !report;
        try
        {
          List.SelectedIndex = i;
        }
        finally
        {
          _silent = silent;
        }
        List.ScrollIntoView(i);
        return;
      }
    }

    private Control CreateRow(TreeRow row)
    {
      StackPanel panel = new StackPanel() { Orientation = Orientation.Horizontal, Spacing = 4, Margin = new Thickness(row.Depth * 16, 0, 0, 0) };
      TextBlock toggle = new TextBlock() { Text = row.HasChildren ? (row.Expanded ? "\u25BE" : "\u25B8") : " ", Width = 12 };
      toggle.PointerPressed += (s, e) =>
      {
        Toggle(row.Node.Id);
        e.Handled = true;
      };
      panel.Children.Add(toggle);
      (string badge, string color) = Badge(row.Node.Kind);
      panel.Children.Add(new Border()
      {
        Background = new SolidColorBrush(Color.Parse(color)),
        CornerRadius = new CornerRadius(2),
        Padding = new Thickness(3, 0),
        VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock() { Text = badge, FontSize = 10, Foreground = Brushes.White }
      });
      TextBlock text = new TextBlock() { Text = row.Node.Text, FontStyle = row.Node.Guess ? FontStyle.Italic : FontStyle.Normal };
      if (row.Node.Error)
        text.Foreground = Palette.Error;
      panel.Children.Add(text);
      if (row.Node.Tip != null)
        ToolTip.SetTip(panel, row.Node.Tip);
      return panel;
    }

    /// <summary>
    /// The badge of a kind (<see cref="LsMsgPackInspector.ItemModel.Kind"/>, <see cref="LsMsgPackInspector.ObjectModel.Kind"/>), the texts of the VS Code explorer.
    /// </summary>
    public static (string, string) Badge(string kind)
    {
      switch (kind)
      {
        case "str": return ("abc", "#a0522d");
        case "nil": return ("nil", "#808080");
        case "bool": return ("bool", "#a08000");
        case "float": return ("1.5", "#2e7d6e");
        case "int": return ("123", "#3d7a3d");
        case "array": return ("[ ]", "#2f5fa8");
        case "map": return ("{ }", "#6a3fa0");
        case "entry": return ("k:v", "#8a5a00");
        case "bin": return ("bin", "#555555");
        case "ext": return ("ext", "#9b3b3b");
        case "error": return ("!", "#c00000");
        case "root": return ("root", "#444444");
        case "index": return ("idx", "#555555");
        case "tail": return ("tail", "#555555");
        case "sidecar": return ("side", "#555555");
        case "message": return ("hub", "#0b6e99");
        case "prefix": return ("len", "#0b6e99");
        case "handshake": return ("json", "#0b6e99");
        case "compressed": return ("lz4", "#7a4f9e");
        case "limit": return ("\u2026", "#999999");
        default: return ("?", "#666666");
      }
    }
  }
}
