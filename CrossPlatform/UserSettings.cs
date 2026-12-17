// User settings saved with the "Save settings" button and loaded at start-up.
// Windows: %APPDATA%\mp3_tuner\settings-cross.json   macOS: ~/Library/Application Support/mp3_tuner/settings.json
// Fine tune is deliberately NOT saved: it resets to 0 whenever songs are loaded.

using System.Text.Json;

namespace Mp3Tuner;

public sealed class UserSettings
{
    public int Semitones { get; set; }
    public string Mode { get; set; } = "PitchOnly";
    public bool PreserveFormants { get; set; }
    public string SongKey { get; set; } = "";
    public bool Autoplay { get; set; } = true;
    public string OutputDeviceName { get; set; } = "";      // "" = system default
    public bool EqEnabled { get; set; } = true;
    public bool EqApplyWhenProcessing { get; set; }
    public double[] EqGains { get; set; } = new double[16];
    public int ClipSeconds { get; set; } = 20;
    public bool LoopAB { get; set; } = true;
    public bool UseTunedFolder { get; set; } = true;        // true = "Tuned" subfolder beside each song; false = OutputFolder
    public string OutputFolder { get; set; } = "";
    public string LastFolder { get; set; } = "";
    public int WindowX { get; set; } = int.MinValue;
    public int WindowY { get; set; } = int.MinValue;
    public double WindowWidth { get; set; } = 1250;
    public double WindowHeight { get; set; } = 860;
    public bool Maximized { get; set; }
    public double ListWidth { get; set; } = 620;
    public double VisualizerHeight { get; set; } = 300;

    public static string FilePath { get; } = OperatingSystem.IsMacOS()
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Application Support", "mp3_tuner", "settings.json")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "mp3_tuner", "settings-cross.json");

    public static UserSettings Load()
    {
        try
        {
            if (File.Exists(FilePath) && JsonSerializer.Deserialize<UserSettings>(File.ReadAllText(FilePath)) is { } s)
            {
                if (s.EqGains is not { Length: 16 }) s.EqGains = new double[16];
                return s;
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // unreadable settings file: fall back to defaults
        }
        return new UserSettings();
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }
}
