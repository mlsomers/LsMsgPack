using Avalonia.Controls;
using System;
using System.Collections.Generic;
using System.IO;

namespace MsgPackExplorerAvalonia
{
  // File > Recent files: the last files opened, kept in the settings
  public partial class ExplorerWindow
  {
    private const int MaxRecentFiles = 10;

    private MenuItem _recentMenu;

    private MenuItem CreateRecentMenu()
    {
      _recentMenu = new MenuItem() { Header = "_Recent files" };
      UpdateRecentMenu();
      return _recentMenu;
    }

    private void UpdateRecentMenu()
    {
      List<Control> items = new List<Control>();
      List<string> files = _settings.RecentFiles;
      for (int i = 0; i < files.Count; i++)
      {
        string path = files[i];
        // An underscore makes the next letter an access key: doubled it is shown as itself
        string header = string.Concat(i < 9 ? "_" : string.Empty, (i + 1).ToString(), "  ", Path.GetFileName(path).Replace("_", "__"), "   ", Path.GetDirectoryName(path)?.Replace("_", "__"));
        MenuItem item = new MenuItem() { Header = header };
        ToolTip.SetTip(item, path);
        item.Click += (s, e) => Run(() =>
        {
          if (!File.Exists(path))
          {
            ForgetRecentFile(path);
            throw new FileNotFoundException(string.Concat(path, " does not exist any more, it was removed from the recent files."), path);
          }
          return LoadFileAsync(path);
        });
        items.Add(item);
      }
      if (items.Count == 0)
      {
        items.Add(new MenuItem() { Header = "(none)", IsEnabled = false });
      }
      else
      {
        MenuItem clear = new MenuItem() { Header = "_Clear recent files" };
        clear.Click += (s, e) =>
        {
          _settings.RecentFiles.Clear();
          _settings.Save();
          UpdateRecentMenu();
        };
        items.Add(new Separator());
        items.Add(clear);
      }
      _recentMenu.ItemsSource = items;
    }

    /// <summary>
    /// A file that was opened goes to the top of the list.
    /// </summary>
    private void RememberRecentFile(string path)
    {
      string full = Path.GetFullPath(path);
      RemoveRecent(full);
      _settings.RecentFiles.Insert(0, full);
      if (_settings.RecentFiles.Count > MaxRecentFiles)
        _settings.RecentFiles.RemoveRange(MaxRecentFiles, _settings.RecentFiles.Count - MaxRecentFiles);
      _settings.Save();
      UpdateRecentMenu();
    }

    private void ForgetRecentFile(string path)
    {
      RemoveRecent(path);
      _settings.Save();
      UpdateRecentMenu();
    }

    private void RemoveRecent(string path)
    {
      // Paths are case-insensitive on Windows (and by default on macOS, but a case-sensitive volume would lose a file there)
      StringComparison comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
      List<string> files = _settings.RecentFiles;
      for (int i = files.Count - 1; i >= 0; i--)
      {
        if (string.Equals(files[i], path, comparison))
          files.RemoveAt(i);
      }
    }
  }
}
