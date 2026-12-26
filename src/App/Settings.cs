using System.Text.Json;

namespace SciRescue.App;

sealed class Settings
{
    static string FilePath => Path.Combine(Program.DataFolder, "settings.json");

    public string Language { get; set; } = "en";
    public string Theme { get; set; } = "dark";
    public string View { get; set; } = "grid";
    public int Tile { get; set; } = 168;
    public bool HideTiny { get; set; } = true;
    public bool CheckUpdates { get; set; } = true;
    public string Layout { get; set; } = "Original";

    public static Settings Load()
    {
        try { return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new Settings(); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return new Settings(); }
    }

    public void Save()
    {
        try { File.WriteAllText(FilePath, JsonSerializer.Serialize(this)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
