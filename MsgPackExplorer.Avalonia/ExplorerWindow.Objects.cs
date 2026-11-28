using Avalonia.Controls;
using LsMsgPackInspector;
using System.Collections.Generic;

namespace MsgPackExplorerAvalonia
{
  // The objects the data was written from (ObjectDebugger's RootObject through the model): a tree with its properties below the MsgPack tree.
  // Selecting an item selects the object it belongs to; selecting an object selects its first item and all of its bytes.
  public partial class ExplorerWindow
  {
    private readonly FlatTree _objectTree = new FlatTree();
    private readonly PropertyGrid _objectProps = new PropertyGrid();
    private ObjectsMode _objectsMode = ObjectsMode.Auto;
    private MenuItem _objectsItem;

    private Control CreateObjectsPane()
    {
      _objectTree.Selected += OnObjectSelected;
      _objectProps.LinkClicked += (id) => _tree.Select(id, true); // the item a reference goes to, and so its object
      return Split(Captioned("Objects", _objectTree.List), Captioned("Object properties", _objectProps.View), false, 3, 2);
    }

    private MenuItem CreateObjectsMenuItem()
    {
      _objectsItem = new MenuItem() { Header = "_Objects", ToggleType = MenuItemToggleType.CheckBox };
      ToolTip.SetTip(_objectsItem, ObjectsTip(null));
      _objectsItem.Click += (s, e) =>
      {
        // Only for this data: new data shows them when it was likely written from objects
        _objectsMode = _model.Objects != null ? ObjectsMode.Hide : ObjectsMode.Show;
        _objectsItem.IsChecked = _objectsMode == ObjectsMode.Show;
        if (_source != null)
          Run(() => LoadAsync(_bytes, _path, _source, true));
      };
      return _objectsItem;
    }

    private static string ObjectsTip(string reason)
    {
      const string tip = "Show the objects the data was written from (switched on when the data looks like objects).";
      return string.IsNullOrEmpty(reason) ? tip : string.Concat(tip, "\n", reason);
    }

    private void ShowObjectsPane(bool visible)
    {
      _body.RowDefinitions[1].Height = new Avalonia.Controls.GridLength(visible ? 4 : 0);
      _body.RowDefinitions[2].Height = visible ? new Avalonia.Controls.GridLength(1, Avalonia.Controls.GridUnitType.Star) : new Avalonia.Controls.GridLength(0);
      for (int i = 1; i < _body.Children.Count; i++)
        _body.Children[i].IsVisible = visible; // the splitter and the pane
    }

    private void ShowObjects(ObjectsModel objects)
    {
      _objectsItem.IsChecked = objects != null;
      ToolTip.SetTip(_objectsItem, ObjectsTip(_model.ObjectReason));
      ShowObjectsPane(objects != null);
      if (objects is null)
      {
        _objectTree.SetNodes(new List<TreeNode>(), null);
        _objectProps.Show(null);
        return;
      }
      List<TreeNode> nodes = new List<TreeNode>(objects.Nodes.Count);
      for (int i = 0; i < objects.Nodes.Count; i++)
      {
        ObjectModel node = objects.Nodes[i];
        string tip = node.Error ?? (node.Guess ? string.Concat(node.Text, "\nThe type is inferred from the shape of the data (no type id).") : null);
        nodes.Add(new TreeNode() { Id = node.Id, Parent = node.Parent, Kind = node.Kind, Text = node.Text, Guess = node.Guess, Error = node.Error != null, Tip = tip });
      }
      _objectTree.SetNodes(nodes, objects.Truncated && nodes.Count > 0 ? LimitText() : null);
      if (nodes.Count > 0)
      {
        _objectTree.Select(0, false);
        _objectProps.Show(objects.Nodes[0].Props);
      }
      else
      {
        _objectProps.Show(null);
      }
    }

    /// <summary>
    /// The object the item belongs to: its own, or the one of the closest container it is in (the root for the schema).
    /// </summary>
    private void SelectObjectFor(int id)
    {
      ObjectsModel objects = _model.Objects;
      if (objects is null || objects.Nodes.Count == 0)
        return;
      int target = -1;
      for (int current = id; current >= 0 && target < 0; current = _model.Items[current].Parent)
        target = current < objects.ItemObjects.Count ? objects.ItemObjects[current] : -1;
      if (target < 0)
        target = 0;
      _objectTree.Select(target, false);
      _objectProps.Show(objects.Nodes[target].Props);
    }

    /// <param name="id">-1: the row of the limit</param>
    private void OnObjectSelected(int id)
    {
      ObjectsModel objects = _model.Objects;
      if (objects is null || id < 0 || id >= objects.Nodes.Count)
      {
        _objectProps.ShowMessage("More objects are not shown, choose a higher limit.");
        return;
      }
      ObjectModel node = objects.Nodes[id];
      _objectProps.Show(node.Props);
      // Its first item in the MsgPack tree, and all of its bytes in the hex view
      _syncing = true;
      try
      {
        if (node.Item >= 0)
          _tree.Select(node.Item, true);
        if (node.Start >= 0)
          SetHexSelection(node.Start, node.End, true);
      }
      finally
      {
        _syncing = false;
      }
    }
  }
}
