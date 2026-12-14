using System.IO;
using System.Text.Json.Nodes;
using System.Windows;

namespace VibeBooks.App;

internal sealed class ThemeManager(string dataFolder)
{
    private readonly string settings = Path.Combine(dataFolder, "settings.json");
    public bool IsDark { get; private set; }

    public void Initialize()
    {
        try { IsDark = Read()["theme"]?.ToString() == "dark"; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { }
        Apply();
    }

    public void Toggle()
    {
        IsDark = !IsDark;
        Apply();
        JsonObject preferences;
        try { preferences = Read(); }
        catch (System.Text.Json.JsonException) { preferences = new(); }
        preferences["theme"] = IsDark ? "dark" : "light";
        var temporary = settings + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, preferences.ToJsonString());
            File.Move(temporary, settings, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }

    private JsonObject Read() => File.Exists(settings) ? JsonNode.Parse(File.ReadAllText(settings)) as JsonObject ?? new() : new();

    private void Apply() => Application.Current.Resources.MergedDictionaries[0] = new ResourceDictionary
    {
        Source = new Uri($"pack://application:,,,/VibeBooks.App;component/Themes/{(IsDark ? "Dark" : "Light")}.xaml", UriKind.Absolute)
    };
}
