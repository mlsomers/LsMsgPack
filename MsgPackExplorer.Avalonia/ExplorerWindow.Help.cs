using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Styling;

namespace MsgPackExplorerAvalonia
{
  // View > Theme and the Help menu
  public partial class ExplorerWindow
  {
    private MenuItem[] _themeItems;

    private MenuItem CreateThemeMenu()
    {
      ThemeChoice[] choices = new ThemeChoice[] { ThemeChoice.System, ThemeChoice.Light, ThemeChoice.Dark };
      string[] texts = new string[] { "_System", "_Light", "_Dark" };
      _themeItems = new MenuItem[choices.Length];
      for (int i = 0; i < choices.Length; i++)
      {
        ThemeChoice choice = choices[i];
        MenuItem item = new MenuItem() { Header = texts[i], ToggleType = MenuItemToggleType.Radio, IsChecked = _settings.Theme == choice };
        item.Click += (s, e) =>
        {
          _settings.Theme = choice;
          _settings.Save();
          for (int j = 0; j < _themeItems.Length; j++)
            _themeItems[j].IsChecked = choices[j] == choice;
          RequestTheme();
        };
        _themeItems[i] = item;
      }
      MenuItem menu = new MenuItem() { Header = "_Theme", ItemsSource = _themeItems };
      ToolTip.SetTip(menu, "System follows the light or dark preference of the desktop.");
      return menu;
    }

    /// <summary>
    /// The theme of the settings for the whole application (the dialogs too).
    /// </summary>
    private void RequestTheme()
    {
      Avalonia.Application.Current.RequestedThemeVariant = _settings.Theme == ThemeChoice.Light ? ThemeVariant.Light : _settings.Theme == ThemeChoice.Dark ? ThemeVariant.Dark : ThemeVariant.Default;
      ApplyTheme();
    }

    /// <summary>
    /// The colors of the theme in use (also when the desktop switches): the palette, and the hex lines filled again with it.
    /// </summary>
    private void ApplyTheme()
    {
      Palette.Apply(Avalonia.Application.Current.ActualThemeVariant == ThemeVariant.Dark);
      foreach (TextBlock row in _hexRows)
        FillHexRow(row);
    }

    private MenuItem CreateHelpMenu()
    {
      MenuItem documentation = new MenuItem() { Header = "_Documentation", InputGesture = new KeyGesture(Key.F1) };
      ToolTip.SetTip(documentation, AboutDialog.DocumentationUrl);
      documentation.Click += (s, e) => Run(() => AboutDialog.OpenUrlAsync(this, AboutDialog.DocumentationUrl));
      MenuItem about = new MenuItem() { Header = "_About MsgPack Explorer" };
      about.Click += (s, e) => Run(() => AboutDialog.ShowAsync(this));
      return new MenuItem() { Header = "_Help", ItemsSource = new Control[] { documentation, new Separator(), about } };
    }
  }
}
