using Avalonia.Media;

namespace MsgPackExplorerAvalonia
{
  /// <summary>
  /// The colors the explorer chooses itself (Fluent colors the controls), in a light and a dark variant.
  /// The brushes stay the same objects and change their color, so what uses them repaints (the hex lines are filled again, see <see cref="ExplorerWindow"/>).
  /// </summary>
  public static class Palette
  {
    /// <summary>
    /// The bytes holding the type of a value (the VS Code explorer's colors: its charts red and blue).
    /// </summary>
    public static readonly SolidColorBrush TypeByte = new SolidColorBrush();
    public static readonly SolidColorBrush LengthByte = new SolidColorBrush();

    /// <summary>
    /// The background of the selected bytes in the hex view.
    /// </summary>
    public static readonly SolidColorBrush Selection = new SolidColorBrush();
    public static readonly SolidColorBrush HexOffset = new SolidColorBrush();
    public static readonly SolidColorBrush HexText = new SolidColorBrush();

    /// <summary>
    /// The background of a category in the property grids.
    /// </summary>
    public static readonly SolidColorBrush Header = new SolidColorBrush();

    /// <summary>
    /// Pane captions and messages in place of properties.
    /// </summary>
    public static readonly SolidColorBrush Caption = new SolidColorBrush();
    public static readonly SolidColorBrush Error = new SolidColorBrush();
    public static readonly SolidColorBrush Splitter = new SolidColorBrush();

    /// <summary>
    /// The background of Fluent's lists, for panels that belong to one (the description below a property grid).
    /// </summary>
    public static readonly SolidColorBrush Panel = new SolidColorBrush();

    /// <summary>
    /// A property value that goes to another item (a reference).
    /// </summary>
    public static readonly SolidColorBrush Link = new SolidColorBrush();

    static Palette()
    {
      Apply(false);
    }

    public static void Apply(bool dark)
    {
      TypeByte.Color = Color.Parse(dark ? "#f14c4c" : "#e51400");
      LengthByte.Color = Color.Parse(dark ? "#3794ff" : "#1a85ff");
      Selection.Color = Color.Parse(dark ? "#2e5a3c" : "#c6efce");
      HexOffset.Color = Color.Parse(dark ? "#858585" : "#808080");
      HexText.Color = Color.Parse(dark ? "#a0a0a0" : "#696969");
      Header.Color = Color.Parse(dark ? "#333337" : "#eeeeee");
      Caption.Color = Color.Parse(dark ? "#9d9d9d" : "#666666");
      Error.Color = Color.Parse(dark ? "#f14c4c" : "#c00000");
      Splitter.Color = Color.Parse(dark ? "#3c3c3c" : "#d3d3d3");
      Panel.Color = Color.Parse(dark ? "#2b2b2b" : "#f2f2f2");
      Link.Color = Color.Parse(dark ? "#3794ff" : "#006ab1");
    }
  }
}
