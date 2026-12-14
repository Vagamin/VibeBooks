using VibeBooks.Core;

namespace VibeBooks.Storage;

public sealed partial class SqliteCatalog
{
    public IReadOnlyList<CatalogAttachment> GetAttachments()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT details FROM books WHERE json_array_length(details, '$.Files') > 0 ORDER BY title_key, authors_key, id";
        using var reader = command.ExecuteReader();
        var result = new List<CatalogAttachment>();
        while (reader.Read())
            if (ReadBook(reader.GetString(0)) is { } book)
                result.AddRange(book.Files.Select(file => new CatalogAttachment(book.Id, book.Title, file)));
        return result;
    }

    public int RepairAttachments(IReadOnlyCollection<AttachmentRepair> repairs)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        var count = 0;
        foreach (var group in repairs.GroupBy(r => r.Attachment.BookId))
        {
            var book = FindBook(command, group.Key) ?? throw new InvalidOperationException("Карточка больше не существует.");
            var files = book.Files.ToArray();
            foreach (var repair in group)
            {
                var previous = repair.Attachment.File;
                var index = Array.IndexOf(files, previous);
                if (index < 0) throw new InvalidOperationException("Вложения изменились. Проверьте пути заново.");
                if (!Path.IsPathFullyQualified(repair.NewPath)) throw new ArgumentException("Укажите полный путь к вложению.");
                var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(repair.NewPath));
                var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
                if (string.Equals(previous.Path, path, comparison)) continue;
                if (!(previous.IsFolder ? Directory.Exists(path) : File.Exists(path)))
                    throw new IOException($"Вложение недоступно: {path}");
                if (files.Where((_, i) => i != index).Any(f => f.IsFolder == previous.IsFolder && string.Equals(f.Path, path, comparison)))
                    throw new InvalidOperationException($"Этот путь уже прикреплён к книге «{book.Title}»: {path}");
                files[index] = previous with { Path = path };
                AppendActivity(command, ActivityKind.AttachmentRelinked, book, files[index].Name);
                count++;
            }
            UpdateDetails(command, book with { Files = files });
        }
        transaction.Commit();
        return count;
    }
}
