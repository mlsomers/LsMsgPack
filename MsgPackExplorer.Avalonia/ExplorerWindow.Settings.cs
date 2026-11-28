using Avalonia.Controls;
using Avalonia.Layout;
using LsMsgPack;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace MsgPackExplorerAvalonia
{
  // How the data is read: the display limit and endianness in the toolbar, ignoring errors (Tools) and the LsMsgPack extensions (View), as in the WinForms explorer
  public partial class ExplorerWindow
  {
    private static readonly long[] Limits = new long[] { 500, 1000, 10000, 100000, 0 };
    private static readonly EndianAction[] EndianValues = new EndianAction[] { EndianAction.SwapIfCurrentSystemIsLittleEndian, EndianAction.NeverSwap, EndianAction.AlwaysSwap };
    private static readonly string[] EndianTexts = new string[] { "Reorder if system is little endian (default)", "Never reorder", "Always reorder" };
    private const string LimitTip = "More items take longer to process and it may seem like the application freezes for a while";
    private const string EndianTip = "Override specification (for debugging purposes). MsgPack is big-endian: on little-endian systems the bytes of numbers are reordered.";

    private readonly ExplorerSettings _settings = ExplorerSettings.Load();
    private readonly List<long> _limits = new List<long>(Limits);
    private ComboBox _limitBox;
    private ComboBox _endianBox;
    private MenuItem _continueItem;
    private MenuItem _extensionsItem;

    private MenuItem CreateViewMenu()
    {
      _extensionsItem = new MenuItem() { Header = "LsMsgPack _extensions", ToggleType = MenuItemToggleType.CheckBox, IsChecked = _settings.LsMsgPackExtensions };
      ToolTip.SetTip(_extensionsItem, "Read extension type 1 as a decimal, 5 as a reference, 6 as a DateTime and the streams LsMsgPack writes (values of unknown length, their index). Off: plain MsgPack, for data of other writers that use these extension types for something else.");
      _extensionsItem.Click += (s, e) =>
      {
        _settings.LsMsgPackExtensions = !_settings.LsMsgPackExtensions;
        _extensionsItem.IsChecked = _settings.LsMsgPackExtensions;
        SettingChanged();
      };
      return new MenuItem() { Header = "_View", ItemsSource = new Control[] { CreateObjectsMenuItem(), new Separator(), _extensionsItem, new Separator(), CreateThemeMenu() } };
    }

    private MenuItem CreateToolsMenu()
    {
      _continueItem = new MenuItem() { Header = "_Keep processing after errors", ToggleType = MenuItemToggleType.CheckBox, IsChecked = _settings.ContinueOnError };
      ToolTip.SetTip(_continueItem, "Enable this to get a \"best effort\" view of contents after an error. Note that the items after an error are not reliable (shown in italics).");
      _continueItem.Click += (s, e) =>
      {
        _settings.ContinueOnError = !_settings.ContinueOnError;
        _continueItem.IsChecked = _settings.ContinueOnError;
        SettingChanged();
      };
      return new MenuItem() { Header = "_Tools", ItemsSource = new Control[] { _continueItem } };
    }

    private void AddSettingsTo(Panel toolbar)
    {
      // A limit of an older version or edited by hand is kept as a choice
      if (!_limits.Contains(_settings.DisplayLimit))
        _limits.Insert(_limits.Count - 1, _settings.DisplayLimit);
      string[] limitTexts = new string[_limits.Count];
      for (int i = 0; i < limitTexts.Length; i++)
        limitTexts[i] = _limits[i] <= 0 ? "All (no limit)" : _limits[i].ToString();
      _limitBox = new ComboBox() { ItemsSource = limitTexts, SelectedIndex = _limits.IndexOf(_settings.DisplayLimit), Width = 130 }; // fixed widths: the search box does not move when the choice changes
      ToolTip.SetTip(_limitBox, LimitTip);
      _limitBox.SelectionChanged += (s, e) =>
      {
        if (_limitBox.SelectedIndex < 0 || _limits[_limitBox.SelectedIndex] == _settings.DisplayLimit)
          return;
        _settings.DisplayLimit = _limits[_limitBox.SelectedIndex];
        SettingChanged();
      };

      _endianBox = new ComboBox() { ItemsSource = EndianTexts, SelectedIndex = System.Array.IndexOf(EndianValues, _settings.Endian), Width = 300 };
      ToolTip.SetTip(_endianBox, EndianTip);
      _endianBox.SelectionChanged += (s, e) =>
      {
        if (_endianBox.SelectedIndex < 0 || EndianValues[_endianBox.SelectedIndex] == _settings.Endian)
          return;
        _settings.Endian = EndianValues[_endianBox.SelectedIndex];
        SettingChanged();
      };

      toolbar.Children.Add(Label("Limit:", LimitTip));
      toolbar.Children.Add(_limitBox);
      toolbar.Children.Add(Label("Endianness:", EndianTip));
      toolbar.Children.Add(_endianBox);
    }

    private static TextBlock Label(string text, string tip)
    {
      TextBlock label = new TextBlock() { Text = text, VerticalAlignment = VerticalAlignment.Center };
      ToolTip.SetTip(label, tip);
      return label;
    }

    /// <summary>
    /// Saves the settings and reads the data again with them, the selected item stays selected.
    /// </summary>
    private void SettingChanged()
    {
      _settings.Save();
      if (_source != null)
        Run(() => LoadAsync(_bytes, _path, _source, true));
    }
  }
}
