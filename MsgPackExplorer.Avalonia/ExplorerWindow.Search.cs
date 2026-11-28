using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using LsMsgPackInspector;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace MsgPackExplorerAvalonia
{
  // The search of the toolbar: strings containing the text and values it converts to (InspectorDocument.Search, ObjectDebugger's ItemSearch),
  // the first step searches all the data, the next ones move through the items found
  public partial class ExplorerWindow
  {
    private TextBox _searchBox;
    private ToggleButton _matchCase;
    private Button _searchPrevious;
    private Button _searchNext;
    private TextBlock _searchCount;
    private SearchResultModel _searchResult;
    private int _searchPosition;
    private int _searchGeneration; // a result of an older search (other text, other data) is dropped

    private void AddSearchTo(Panel toolbar)
    {
      _searchBox = new TextBox() { PlaceholderText = "Search", Width = 200 };
      ToolTip.SetTip(_searchBox, "Search strings containing the text, and values it converts to (numbers, true/false, null, Guids, dates and times). Enter: next, Shift+Enter: previous, Escape: clear. Ctrl+F, F3.");
      _searchBox.TextChanged += (s, e) => ResetSearch();
      // Tunnel: before the TextBox sees the keys
      _searchBox.AddHandler(KeyDownEvent, (s, e) =>
      {
        if (e.Key == Key.Enter)
        {
          SearchStep(e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1);
          e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
          _searchBox.Text = string.Empty;
          e.Handled = true;
        }
      }, RoutingStrategies.Tunnel);

      _matchCase = new ToggleButton() { Content = "Aa", IsChecked = _settings.MatchCase, Padding = new Avalonia.Thickness(6, 2) };
      ToolTip.SetTip(_matchCase, "Match case (of strings containing the text)");
      _matchCase.IsCheckedChanged += (s, e) =>
      {
        _settings.MatchCase = _matchCase.IsChecked == true;
        _settings.Save();
        ResetSearch();
      };
      _searchPrevious = new Button() { Content = "<", Padding = new Avalonia.Thickness(8, 2) };
      ToolTip.SetTip(_searchPrevious, "Previous (Shift+Enter, Shift+F3)");
      _searchPrevious.Click += (s, e) => SearchStep(-1);
      _searchNext = new Button() { Content = ">", Padding = new Avalonia.Thickness(8, 2) };
      ToolTip.SetTip(_searchNext, "Next (Enter, F3)");
      _searchNext.Click += (s, e) => SearchStep(1);
      _searchCount = new TextBlock() { Text = "0/0", VerticalAlignment = VerticalAlignment.Center, MinWidth = 40 };

      toolbar.Children.Add(_searchBox);
      toolbar.Children.Add(_matchCase);
      toolbar.Children.Add(_searchPrevious);
      toolbar.Children.Add(_searchNext);
      toolbar.Children.Add(_searchCount);
      ResetSearch();
    }

    /// <summary>
    /// Ctrl+F goes to the search box, F3 and Shift+F3 to the next and previous item found.
    /// </summary>
    private bool HandleSearchKey(KeyEventArgs e)
    {
      if (e.Key == Key.F && e.KeyModifiers == CommandModifiers())
      {
        _searchBox.Focus();
        _searchBox.SelectAll();
        return true;
      }
      if (e.Key == Key.F3)
      {
        SearchStep(e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1);
        return true;
      }
      return false;
    }

    /// <summary>
    /// Other text, case or data: the next step searches again.
    /// </summary>
    private void ResetSearch()
    {
      _searchGeneration++;
      _searchResult = null;
      bool hasText = !string.IsNullOrEmpty(_searchBox.Text);
      _searchPrevious.IsEnabled = hasText;
      _searchNext.IsEnabled = hasText;
      _searchCount.Text = "0/0";
      ToolTip.SetTip(_searchCount, null);
    }

    private void SearchStep(int step)
    {
      string text = _searchBox.Text;
      if (string.IsNullOrEmpty(text) || _source is null)
        return;
      if (_searchResult is null)
      {
        Run(() => SearchAsync(text, _matchCase.IsChecked == true));
        return;
      }
      _searchPosition += step;
      ShowSearchPosition();
    }

    private async Task SearchAsync(string text, bool matchCase)
    {
      int generation = _searchGeneration;
      _searchCount.Text = "...";
      _searchPrevious.IsEnabled = false;
      _searchNext.IsEnabled = false;
      SearchResultModel result;
      await _documentGate.WaitAsync(); // not while the data is read
      try
      {
        result = await Task.Run(() => _document.Search(text, matchCase));
      }
      finally
      {
        _documentGate.Release();
      }
      if (generation != _searchGeneration)
        return;
      _searchResult = result;
      _searchPosition = 0;
      ShowSearchPosition();
    }

    private void ShowSearchPosition()
    {
      List<int> displayed = _searchResult.Displayed;
      int count = displayed.Count;
      _searchPosition = count == 0 ? 0 : System.Math.Max(0, System.Math.Min(_searchPosition, count - 1));
      // Items beyond the display limit are not in the tree: counted, but they cannot be selected
      string text = string.Concat(count == 0 ? "0" : (_searchPosition + 1).ToString(), "/", count.ToString());
      if (_searchResult.Total > count)
        text = string.Concat(text, "/", _searchResult.Total.ToString());
      _searchCount.Text = text;
      ToolTip.SetTip(_searchCount, _searchResult.Total > count ? "Position / found within the display limit / found in all the data" : "Position / found");
      _searchPrevious.IsEnabled = _searchPosition > 0;
      _searchNext.IsEnabled = _searchPosition < count - 1;
      if (count > 0)
        _tree.Select(displayed[_searchPosition], true);
    }
  }
}
