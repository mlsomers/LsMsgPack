using LsMsgPack;
using LsMsgPackInspector;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MsgPackExplorerAvalonia
{
  public enum ThemeChoice
  {
    /// <summary>
    /// The light or dark preference of the desktop.
    /// </summary>
    System,
    Light,
    Dark
  }

  /// <summary>
  /// How the data is read and searched, and the theme, kept between runs (as the VS Code explorer keeps its settings) in the user's configuration folder.
  /// </summary>
  public class ExplorerSettings
  {
    private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions()
    {
      WriteIndented = true,
      Converters = { new JsonStringEnumConverter() }
    };

    /// <summary>
    /// The number of tree items shown, 0 for all of them.
    /// </summary>
    public long DisplayLimit { get; set; } = 1000;
    public EndianAction Endian { get; set; } = EndianAction.SwapIfCurrentSystemIsLittleEndian;

    /// <summary>
    /// Keep reading after a breaking error (the items after it are not reliable).
    /// </summary>
    public bool ContinueOnError { get; set; }

    /// <summary>
    /// Read the extension types LsMsgPack writes (decimal, reference, DateTime, streams), off for plain MsgPack.
    /// </summary>
    public bool LsMsgPackExtensions { get; set; } = true;

    public bool MatchCase { get; set; }

    public ThemeChoice Theme { get; set; }

    /// <summary>
    /// The files opened last, the most recent first.
    /// </summary>
    public List<string> RecentFiles { get; set; } = new List<string>();

    /// <summary>
    /// ~/.config/MsgPackExplorer/settings.json on Linux, %APPDATA%\MsgPackExplorer\settings.json on Windows.
    /// </summary>
    public static string FilePath
    {
      get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MsgPackExplorer", "settings.json"); }
    }

    /// <summary>
    /// The saved settings, the defaults when there are none or they cannot be read.
    /// </summary>
    public static ExplorerSettings Load()
    {
      try
      {
        string path = FilePath;
        if (File.Exists(path))
          return JsonSerializer.Deserialize<ExplorerSettings>(File.ReadAllText(path), JsonOptions) ?? new ExplorerSettings();
      }
      catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException)
      {
        Console.Error.WriteLine(string.Concat("The settings could not be read: ", ex.Message));
      }
      return new ExplorerSettings();
    }

    /// <summary>
    /// Not being able to save them (a read-only home folder) does not stop the explorer.
    /// </summary>
    public void Save()
    {
      try
      {
        string path = FilePath;
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllText(path, JsonSerializer.Serialize(this, JsonOptions));
      }
      catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
      {
        Console.Error.WriteLine(string.Concat("The settings could not be saved: ", ex.Message));
      }
    }

    public InspectorSettings ToInspectorSettings()
    {
      return new InspectorSettings()
      {
        DisplayLimit = DisplayLimit,
        Endian = Endian,
        ContinueOnError = ContinueOnError,
        LsMsgPackExtensions = LsMsgPackExtensions
      };
    }
  }
}
