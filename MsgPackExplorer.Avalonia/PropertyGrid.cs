using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using LsMsgPackInspector;
using System;
using System.Collections.Generic;

namespace MsgPackExplorerAvalonia
{
  /// <summary>
  /// Read-only properties grouped by category, the categories sorted, with the name and description of the selected one below (as a categorized PropertyGrid and the VS Code explorer).
  /// </summary>
  public class PropertyGrid
  {
    private readonly ListBox _list = new ListBox();
    private readonly TextBlock _name = new TextBlock() { FontWeight = FontWeight.Bold };
    private readonly SelectableTextBlock _description = new SelectableTextBlock() { TextWrapping = TextWrapping.Wrap };
    private string _selectedName; // the property selected for the next object or item too, as a PropertyGrid does

    public PropertyGrid()
    {
      _list.ItemTemplate = ExplorerWindow.RowTemplate<PropModel>(CreateRow);
      // Enter on a link follows it, as a click on its value (tunnel: before the list item sees the key)
      _list.AddHandler(InputElement.KeyDownEvent, (s, e) =>
      {
        if (e.Key == Key.Enter && _list.SelectedItem is PropModel prop && prop.Link.HasValue)
        {
          LinkClicked?.Invoke(prop.Link.Value);
          e.Handled = true;
        }
      }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
      _list.SelectionChanged += (s, e) =>
      {
        if (_list.SelectedItem is PropModel prop)
        {
          _selectedName = prop.Name;
          ShowDescription(prop);
        }
      };
      StackPanel description = new StackPanel() { Margin = new Thickness(6, 4), Spacing = 2 };
      description.Children.Add(_name);
      description.Children.Add(_description);
      ScrollViewer descriptionScroll = new ScrollViewer() { Content = description, Background = Palette.Panel };
      Grid grid = new Grid() { RowDefinitions = new RowDefinitions("*,4,64") };
      GridSplitter splitter = new GridSplitter() { Background = Palette.Splitter };
      Grid.SetRow(splitter, 1);
      Grid.SetRow(descriptionScroll, 2);
      grid.Children.Add(_list);
      grid.Children.Add(splitter);
      grid.Children.Add(descriptionScroll);
      View = grid;
    }

    public Control View { get; }

    /// <summary>
    /// The value of a link was clicked: the id of the item it goes to (<see cref="PropModel.Link"/>).
    /// </summary>
    public event Action<int> LinkClicked;

    /// <summary>
    /// Shows other properties (null: none), the property of the same name stays selected.
    /// </summary>
    public void Show(List<PropModel> source)
    {
      if (source is null)
      {
        ShowMessage(null);
        return;
      }
      SortedDictionary<string, List<PropModel>> categories = new SortedDictionary<string, List<PropModel>>(StringComparer.Ordinal);
      for (int i = 0; i < source.Count; i++)
      {
        PropModel prop = source[i];
        string category = prop.Category ?? "Misc";
        if (!categories.TryGetValue(category, out List<PropModel> group))
        {
          group = new List<PropModel>();
          categories.Add(category, group);
        }
        group.Add(prop);
      }
      List<PropModel> props = new List<PropModel>(source.Count + categories.Count);
      int selected = -1;
      foreach (KeyValuePair<string, List<PropModel>> category in categories)
      {
        props.Add(new PropModel() { Category = category.Key }); // a header row: no name
        for (int i = 0; i < category.Value.Count; i++)
        {
          if (selected < 0 && string.Equals(category.Value[i].Name, _selectedName, StringComparison.Ordinal))
            selected = props.Count;
          props.Add(category.Value[i]);
        }
      }
      string selectedName = _selectedName;
      _list.ItemsSource = props;
      _selectedName = selectedName; // replacing the rows cleared the selection
      if (selected >= 0)
        _list.SelectedIndex = selected;
      else
        ShowDescription(null);
    }

    /// <summary>
    /// No properties, a message in their place (null for none).
    /// </summary>
    public void ShowMessage(string message)
    {
      string selectedName = _selectedName;
      _list.ItemsSource = message is null ? null : new[] { new PropModel() { Value = message } };
      _selectedName = selectedName;
      ShowDescription(null);
    }

    private void ShowDescription(PropModel prop)
    {
      _name.Text = prop is null ? string.Empty : prop.Name ?? prop.Category;
      _description.Text = prop?.Description ?? string.Empty;
    }

    private Control CreateRow(PropModel prop)
    {
      if (prop.Name is null && prop.Category is null) // a message
        return new TextBlock() { Text = prop.Value, Foreground = Palette.Caption, FontStyle = FontStyle.Italic, TextWrapping = TextWrapping.Wrap };
      if (prop.Name is null)
        return new TextBlock() { Text = prop.Category, FontWeight = FontWeight.Bold, Background = Palette.Header };
      Grid grid = new Grid() { ColumnDefinitions = new ColumnDefinitions("*,*") };
      TextBlock name = new TextBlock() { Text = prop.Name, Margin = new Thickness(12, 0, 0, 0) };
      TextBlock value = new TextBlock() { Text = prop.Value, TextTrimming = TextTrimming.CharacterEllipsis };
      ToolTip.SetTip(value, prop.Value);
      if (prop.Link.HasValue)
      {
        // A reference (ReferenceHandling.Preserve): its target in the MsgPack tree
        int link = prop.Link.Value;
        value.Foreground = Palette.Link;
        value.TextDecorations = TextDecorations.Underline;
        value.Cursor = new Cursor(StandardCursorType.Hand);
        ToolTip.SetTip(value, string.Concat(prop.Value, "\nGo to the value it refers to (click, or Enter)"));
        value.PointerPressed += (s, e) => LinkClicked?.Invoke(link);
      }
      Grid.SetColumn(value, 1);
      grid.Children.Add(name);
      grid.Children.Add(value);
      return grid;
    }
  }
}
