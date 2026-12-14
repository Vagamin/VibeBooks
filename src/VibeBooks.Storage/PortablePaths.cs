namespace VibeBooks.Storage;

public static class PortablePaths
{
    public static string Store(string root, string path)
    {
        if (!Path.IsPathFullyQualified(path)) return path;
        var relative = Path.GetRelativePath(root, path);
        return IsInside(relative) ? relative : path;
    }

    public static string Resolve(string root, string path) => Path.IsPathFullyQualified(path) ? path
        : IsInside(Path.GetRelativePath(root, Path.GetFullPath(path, root))) ? Path.GetFullPath(path, root)
        : throw new ArgumentException("Относительный путь выходит за пределы папки данных.");

    public static string Rebase(string oldRoot, string newRoot, string path)
    {
        var relative = Store(oldRoot, path);
        return Resolve(newRoot, relative);
    }

    private static bool IsInside(string relative) => !Path.IsPathRooted(relative) && relative != ".."
        && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
}
