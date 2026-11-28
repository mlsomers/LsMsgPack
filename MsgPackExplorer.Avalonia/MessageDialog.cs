using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using System.Threading.Tasks;

namespace MsgPackExplorerAvalonia
{
  /// <summary>
  /// A message with an OK button (Avalonia has no message box). The text can be selected and copied.
  /// </summary>
  public class MessageDialog : Window
  {
    private MessageDialog(string title, string message)
    {
      Title = title;
      SizeToContent = SizeToContent.WidthAndHeight;
      MaxWidth = 640;
      CanResize = false;
      WindowStartupLocation = WindowStartupLocation.CenterOwner;
      ShowInTaskbar = false;

      Button ok = new Button() { Content = "OK", IsDefault = true, IsCancel = true, MinWidth = 80, HorizontalAlignment = HorizontalAlignment.Right };
      ok.Click += (s, e) => Close();
      StackPanel panel = new StackPanel() { Margin = new Thickness(16), Spacing = 16 };
      panel.Children.Add(new SelectableTextBlock() { Text = message, TextWrapping = Avalonia.Media.TextWrapping.Wrap });
      panel.Children.Add(ok);
      Content = panel;
    }

    public static Task ShowAsync(Window owner, string title, string message)
    {
      return new MessageDialog(title, message).ShowDialog(owner);
    }
  }
}
