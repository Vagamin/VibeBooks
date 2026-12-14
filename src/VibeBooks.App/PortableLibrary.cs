using System.IO;
using VibeBooks.Storage;

namespace VibeBooks.App;

internal static class PortableLibrary
{
    public const string FolderName = "VibeBooks-data";
    public static string Folder { get; } = Path.Combine(AppContext.BaseDirectory, FolderName);

    public static FileStream Lock(string folder)
    {
        // Keep the lock beside the data directory so first-run migration can rename the directory atomically.
        return new FileStream(folder + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    public static SqliteCatalog Open(string folder, string legacy)
    {
        var oldDatabase = Path.Combine(legacy, "catalog.db");
        var database = Path.Combine(folder, "catalog.db");
        if (!Directory.Exists(folder) && File.Exists(oldDatabase))
        {
            var staged = folder + ".migration-" + Guid.NewGuid().ToString("N");
            Directory.CreateDirectory(staged);
            try
            {
                var stagingDb = Path.Combine(staged, "catalog.db");
                SqliteCatalog.CopyDatabase(oldDatabase, stagingDb);
                new SqliteCatalog(stagingDb, staged, pooling: false).RelocatePaths(legacy);
                foreach (var name in new[] { "covers", "books", "backups" }) CopyFolder(Path.Combine(legacy, name), Path.Combine(staged, name));
                foreach (var name in new[] { "settings.json", "openlibrary.disabled" })
                {
                    var source = Path.Combine(legacy, name);
                    if (File.Exists(source)) File.Copy(source, Path.Combine(staged, name));
                }
                if (File.Exists(Path.Combine(legacy, "library-settings.json")))
                {
                    var previous = new LibraryPreferences(legacy).Load();
                    new LibraryPreferences(staged).Save(new(PortablePaths.Rebase(legacy, staged, previous.BooksFolder),
                        PortablePaths.Rebase(legacy, staged, previous.BackupFolder)));
                }
                try { Directory.Move(staged, folder); }
                catch (IOException) when (File.Exists(database)) { } // Another instance finished migrating first.
            }
            finally { if (Directory.Exists(staged)) Directory.Delete(staged, recursive: true); }
        }

        foreach (var name in new[] { "covers", "books", "backups" }) Directory.CreateDirectory(Path.Combine(folder, name));
        return new SqliteCatalog(database, folder);
    }

    private static void CopyFolder(string source, string destination)
    {
        if (!Directory.Exists(source) || File.GetAttributes(source).HasFlag(FileAttributes.ReparsePoint)) return;
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.EnumerateFiles(source))
            if (!File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint)) File.Copy(file, Path.Combine(destination, Path.GetFileName(file)));
        foreach (var child in Directory.EnumerateDirectories(source)) CopyFolder(child, Path.Combine(destination, Path.GetFileName(child)));
    }
}
