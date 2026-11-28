using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using System;

namespace MsgPackExplorerAvalonia
{
  public static class Program
  {
    /// <summary>
    /// The file given on the command line, null for an empty window.
    /// </summary>
    internal static string StartFile;

    [STAThread]
    public static int Main(string[] args)
    {
      StartFile = args.Length > 0 ? args[0] : null;
      return AppBuilder.Configure<App>().UsePlatformDetect().StartWithClassicDesktopLifetime(args);
    }
  }

  public class App : Application
  {
    public override void Initialize()
    {
      // The theme is set by the window, from its settings
      Styles.Add(new FluentTheme());
      // Rows as dense as in the WinForms explorer (Fluent's list items are made for touch)
      Styles.Add(new Style(x => x.OfType<ListBoxItem>())
      {
        Setters = { new Setter(ListBoxItem.PaddingProperty, new Thickness(4, 1)), new Setter(Layoutable.MinHeightProperty, 0d) }
      });
    }

    public override void OnFrameworkInitializationCompleted()
    {
      if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        desktop.MainWindow = new ExplorerWindow(Program.StartFile);
      base.OnFrameworkInitializationCompleted();
    }
  }
}
