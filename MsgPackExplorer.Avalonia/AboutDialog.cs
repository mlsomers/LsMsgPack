using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace MsgPackExplorerAvalonia
{
  /// <summary>
  /// Versions, license and links, as the About of the WinForms and VS Code explorers.
  /// </summary>
  public class AboutDialog : Window
  {
    public const string GitHubUrl = "https://github.com/mlsomers/LsMsgPack";
    public const string DocumentationUrl = "https://github.com/mlsomers/LsMsgPack/tree/master/MsgPackExplorer.Avalonia#readme";
    private const string CoffeeUrl = "https://www.buymeacoffee.com/mlsomers";
    private const string PayPalUrl = "https://www.paypal.com/donate/?business=BMSG85VAYSCUC&no_recurring=0&currency_code=EUR";

    private AboutDialog()
    {
      Title = "About MsgPack Explorer";
      SizeToContent = SizeToContent.WidthAndHeight;
      MaxWidth = 640;
      CanResize = false;
      WindowStartupLocation = WindowStartupLocation.CenterOwner;
      ShowInTaskbar = false;

      StackPanel text = new StackPanel() { Spacing = 4 };
      text.Children.Add(new TextBlock() { Text = "MsgPack Explorer", FontSize = 18, FontWeight = FontWeight.Bold });
      text.Children.Add(new TextBlock() { Text = string.Concat("Version ", Version(typeof(AboutDialog).Assembly)) });
      text.Children.Add(new TextBlock() { Text = "Explorer and debugger for MsgPack formatted data.", Margin = new Thickness(0, 8, 0, 0) });
      text.Children.Add(new TextBlock() { Text = string.Concat(Copyright(), ", Apache License 2.0.") });
      text.Children.Add(new SelectableTextBlock()
      {
        Text = string.Concat(
          "LsMsgPackDebug ", Version(typeof(LsMsgPackDebug.MsgPackItem).Assembly),
          ", Avalonia ", typeof(Application).Assembly.GetName().Version?.ToString(),
          ", ", RuntimeInformation.FrameworkDescription, " on ", RuntimeInformation.OSDescription,
          "\nSettings: ", ExplorerSettings.FilePath),
        Foreground = Palette.Caption,
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, 8, 0, 0)
      });

      StackPanel header = new StackPanel() { Orientation = Orientation.Horizontal, Spacing = 16 };
      Image logo = Logo();
      if (logo != null)
        header.Children.Add(logo);
      header.Children.Add(text);

      StackPanel buttons = new StackPanel() { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
      buttons.Children.Add(LinkButton("Open on GitHub", GitHubUrl));
      buttons.Children.Add(LinkButton("Buy me a coffee", CoffeeUrl));
      buttons.Children.Add(LinkButton("Donate via PayPal", PayPalUrl));
      Button ok = new Button() { Content = "OK", IsDefault = true, IsCancel = true, MinWidth = 80 };
      ok.Click += (s, e) => Close();
      buttons.Children.Add(ok);

      StackPanel panel = new StackPanel() { Margin = new Thickness(20), Spacing = 20 };
      panel.Children.Add(header);
      panel.Children.Add(buttons);
      Content = panel;
    }

    public static Task ShowAsync(Window owner)
    {
      return new AboutDialog().ShowDialog(owner);
    }

    /// <summary>
    /// Opens a page in the browser; an error (no browser) becomes a message.
    /// </summary>
    public static async Task OpenUrlAsync(Window window, string url)
    {
      if (!await window.Launcher.LaunchUriAsync(new Uri(url)))
        await MessageDialog.ShowAsync(window, "MsgPack Explorer", string.Concat("The browser could not be started. The address is:\n", url));
    }

    private Button LinkButton(string text, string url)
    {
      Button button = new Button() { Content = text };
      ToolTip.SetTip(button, url);
      button.Click += async (s, e) => await OpenUrlAsync(this, url);
      return button;
    }

    private static Image Logo()
    {
      try
      {
        using (Stream icon = typeof(AboutDialog).Assembly.GetManifestResourceStream("Explore.ico"))
          return new Image() { Source = new Bitmap(icon), Width = 64, Height = 64, VerticalAlignment = VerticalAlignment.Top };
      }
      catch (Exception ex) // an icon the image decoder does not read: the dialog without it
      {
        Console.Error.WriteLine(string.Concat("The logo could not be shown: ", ex.Message));
        return null;
      }
    }

    private static string Version(Assembly assembly)
    {
      AssemblyFileVersionAttribute version = assembly.GetCustomAttribute<AssemblyFileVersionAttribute>();
      return version?.Version ?? assembly.GetName().Version?.ToString();
    }

    private static string Copyright()
    {
      return typeof(AboutDialog).Assembly.GetCustomAttribute<AssemblyCopyrightAttribute>()?.Copyright ?? "Copyright \u00A9 Matheu Louis Somers";
    }
  }
}
