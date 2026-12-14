using System.IO;
using System.Text.Json;
using VibeBooks.Storage;

namespace VibeBooks.App;

internal sealed record LibraryOptions(string BooksFolder, string BackupFolder);

internal sealed class LibraryPreferences(string dataFolder)
{
    private string PathName => Path.Combine(dataFolder, "library-settings.json");

    public LibraryOptions Load()
    {
        try
        {
            if (File.Exists(PathName) && JsonSerializer.Deserialize<LibraryOptions>(File.ReadAllText(PathName)) is { } options
                && !string.IsNullOrWhiteSpace(options.BooksFolder) && !string.IsNullOrWhiteSpace(options.BackupFolder))
                return new(PortablePaths.Resolve(dataFolder, options.BooksFolder), PortablePaths.Resolve(dataFolder, options.BackupFolder));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or ArgumentException) { }
        return new(Path.Combine(dataFolder, "books"), Path.Combine(dataFolder, "backups"));
    }

    public void Save(LibraryOptions options)
    {
        Directory.CreateDirectory(dataFolder);
        var temp = PathName + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(new LibraryOptions(PortablePaths.Store(dataFolder, options.BooksFolder),
                PortablePaths.Store(dataFolder, options.BackupFolder))));
            File.Move(temp, PathName, true);
        }
        finally { File.Delete(temp); }
    }

}
