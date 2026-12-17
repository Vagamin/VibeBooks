using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using VibeBooks.Core;

namespace VibeBooks.Storage;

public sealed partial class SqliteCatalog : ICatalog
{
    private const int SchemaVersion = 3;
    static SqliteCatalog() => SQLitePCL.Batteries_V2.Init();

    private readonly string connectionString;
    private readonly string? portableRoot;

    public SqliteCatalog(string databasePath, string? portableRoot = null, bool pooling = true)
    {
        this.portableRoot = portableRoot is null ? null : Path.GetFullPath(portableRoot);
        databasePath = Path.GetFullPath(databasePath);
        Directory.CreateDirectory(Path.GetDirectoryName(databasePath)!);
        connectionString = new SqliteConnectionStringBuilder { DataSource = databasePath, Pooling = pooling }.ToString();
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "PRAGMA user_version";
        switch (Convert.ToInt32(command.ExecuteScalar()))
        {
            case 0:
                command.CommandText = """
                    CREATE TABLE books (
                        id TEXT PRIMARY KEY NOT NULL,
                        title TEXT NOT NULL,
                        authors TEXT NOT NULL,
                        title_key TEXT NOT NULL,
                        authors_key TEXT NOT NULL,
                        isbn_key TEXT NOT NULL,
                        status INTEGER NOT NULL,
                        details TEXT NOT NULL
                    );
                    CREATE INDEX books_title ON books(title_key, authors_key, id);
                    CREATE INDEX books_status_title ON books(status, title_key, authors_key, id);
                    PRAGMA user_version = 1;
                    """;
                command.ExecuteNonQuery();
                goto case 1;
            case 1:
                command.CommandText = """
                    CREATE TABLE activity (
                        id INTEGER PRIMARY KEY, at_ms INTEGER NOT NULL, kind INTEGER NOT NULL, book_id TEXT,
                        title TEXT NOT NULL, authors TEXT NOT NULL, detail TEXT NOT NULL, status INTEGER
                    );
                    CREATE INDEX activity_kind_id ON activity(kind, id);
                    PRAGMA user_version = 2;
                    """;
                command.ExecuteNonQuery();
                goto case 2;
            case 2:
                command.CommandText = """
                    ALTER TABLE activity ADD COLUMN batch_id TEXT;
                    CREATE INDEX activity_batch_id ON activity(batch_id, id);
                    CREATE INDEX activity_date ON activity(at_ms);
                    PRAGMA user_version = 3;
                    """;
                command.ExecuteNonQuery();
                break;
            case SchemaVersion:
                break;
            default:
                throw new InvalidOperationException("Каталог создан более новой версией VibeBooks.");
        }
        transaction.Commit();
    }

    public IReadOnlyList<BookListItem> Search(string query, ReadingStatus? status = null, bool withFiles = false)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        var clauses = new List<string>();
        var terms = Normalize(query).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Distinct().ToArray();
        for (var i = 0; i < terms.Length; i++)
        {
            var parameter = "$term" + i;
            var compact = terms[i].Replace("-", "").Replace("‑", "");
            var isbnParameter = "$isbn" + i;
            var isbnClause = compact != terms[i] && compact.Length > 0 && compact.Any(char.IsAsciiDigit)
                && compact.TrimEnd('X').All(char.IsAsciiDigit) ? $" OR instr(isbn_key, {isbnParameter}) > 0" : "";
            if (isbnClause.Length > 0) command.Parameters.AddWithValue(isbnParameter, compact);
            clauses.Add($"(instr(title_key, {parameter}) > 0 OR instr(authors_key, {parameter}) > 0 OR instr(isbn_key, {parameter}) > 0{isbnClause})");
            command.Parameters.AddWithValue(parameter, terms[i]);
        }
        if (status is not null)
        {
            clauses.Add("status = $status");
            command.Parameters.AddWithValue("$status", (int)status.Value);
        }
        if (withFiles) clauses.Add("json_array_length(details, '$.Files') > 0");
        var where = clauses.Count == 0 ? "" : " WHERE " + string.Join(" AND ", clauses);
        command.CommandText = "SELECT id, title, authors, status, json_extract(details, '$.CoverPath'), json_extract(details, '$.Genres'), json_extract(details, '$.Shelves'), json_extract(details, '$.Pages'), json_extract(details, '$.Series'), json_extract(details, '$.SeriesNumber') FROM books" + where + " ORDER BY title_key, authors_key, id";
        using var reader = command.ExecuteReader();
        var books = new List<BookListItem>();
        while (reader.Read())
        {
            var shelves = reader.IsDBNull(6) ? null : reader.GetString(6);
            books.Add(new(Guid.Parse(reader.GetString(0)), reader.GetString(1), reader.GetString(2), (ReadingStatus)reader.GetInt32(3),
                reader.IsDBNull(4) ? null : ResolvePath(reader.GetString(4)), reader.IsDBNull(5) ? "" : reader.GetString(5))
            {
                Shelves = shelves is null or "[]" ? [] : JsonSerializer.Deserialize<string[]>(shelves) ?? [],
                Series = reader.GetValue(8).ToString()?.Trim() ?? string.Empty,
                SeriesNumber = reader.GetValue(9).ToString()?.Trim() ?? string.Empty,
                Pages = reader.GetValue(7) is long pages && pages is > 0 and <= int.MaxValue ? (int)pages : null
            });
        }
        return books;
    }

    public int Count()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM books";
        return Convert.ToInt32(command.ExecuteScalar());
    }

    public IReadOnlyList<string> GetShelves()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT DISTINCT shelf.value FROM books, json_each(books.details, '$.Shelves') AS shelf WHERE shelf.type = 'text'";
        using var reader = command.ExecuteReader();
        var names = new List<string>();
        while (reader.Read()) names.Add(reader.GetString(0));
        return names;
    }

    public IReadOnlyList<string> GetGenreFields()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT DISTINCT json_extract(details, '$.Genres') FROM books";
        using var reader = command.ExecuteReader();
        var fields = new List<string>();
        while (reader.Read()) if (!reader.IsDBNull(0)) fields.Add(reader.GetString(0));
        return fields;
    }

    public CatalogStatistics GetStatistics()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT COUNT(*), COUNT(*) FILTER (WHERE json_array_length(details, '$.Files') > 0),
                COUNT(*) FILTER (WHERE status = $planned), COUNT(*) FILTER (WHERE status = $reading),
                COUNT(*) FILTER (WHERE status = $finished) FROM books
            """;
        command.Parameters.AddWithValue("$planned", (int)ReadingStatus.Planned);
        command.Parameters.AddWithValue("$reading", (int)ReadingStatus.Reading);
        command.Parameters.AddWithValue("$finished", (int)ReadingStatus.Finished);
        using var reader = command.ExecuteReader();
        reader.Read();
        return new(reader.GetInt32(0), reader.GetInt32(1), reader.GetInt32(2), reader.GetInt32(3), reader.GetInt32(4));
    }

    public Book? Get(Guid id)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT details FROM books WHERE id = $id";
        command.Parameters.AddWithValue("$id", id.ToString());
        return command.ExecuteScalar() is string json ? ReadBook(json) : null;
    }

    public void Save(Book book)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        var previous = FindBook(command, book.Id);
        Save(command, book);
        RecordChanges(command, previous, book, imported: false);
        transaction.Commit();
    }

    private void Save(SqliteCommand command, Book book)
    {
        if (string.IsNullOrWhiteSpace(book.Title)) throw new ArgumentException("Укажите название книги.");
        book = book with { Title = book.Title.Trim(), Sources = BookSources.Normalize(book.Sources), Shelves = BookSources.Normalize(book.Shelves) };
        command.Parameters.Clear();
        command.CommandText = """
            INSERT INTO books (id, title, authors, title_key, authors_key, isbn_key, status, details)
            VALUES ($id, $title, $authors, $title_key, $authors_key, $isbn_key, $status, $details)
            ON CONFLICT(id) DO UPDATE SET title = excluded.title, authors = excluded.authors,
                title_key = excluded.title_key, authors_key = excluded.authors_key,
                isbn_key = excluded.isbn_key, status = excluded.status, details = excluded.details
            """;
        command.Parameters.AddWithValue("$id", book.Id.ToString());
        command.Parameters.AddWithValue("$title", book.Title);
        command.Parameters.AddWithValue("$authors", book.Authors);
        command.Parameters.AddWithValue("$title_key", Normalize(book.Title));
        command.Parameters.AddWithValue("$authors_key", Normalize(book.Authors));
        command.Parameters.AddWithValue("$isbn_key", Normalize(book.Isbn) + " " + string.Concat(book.Isbn.Where(char.IsLetterOrDigit)).ToUpperInvariant());
        command.Parameters.AddWithValue("$status", (int)book.Status);
        command.Parameters.AddWithValue("$details", WriteBook(book));
        command.ExecuteNonQuery();
    }

    public void Delete(Guid id) => DeleteMany([id]);

    public void DeleteMany(IReadOnlyCollection<Guid> ids)
    {
        if (ids.Count == 0) return;
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        foreach (var id in ids.Distinct())
        {
            if (FindBook(command, id) is not { } book) continue;
            command.CommandText = "DELETE FROM books WHERE id = $id";
            command.ExecuteNonQuery();
            AppendActivity(command, ActivityKind.Deleted, book);
        }
        transaction.Commit();
    }

    // Importers call this after matching a book. Do not overwrite its metadata or existing sources.
    public bool AddSources(Guid id, IReadOnlyCollection<string> sources)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT details FROM books WHERE id = $id";
        command.Parameters.AddWithValue("$id", id.ToString());
        if (command.ExecuteScalar() is not string json || ReadBook(json) is not { } book) return false;
        var merged = BookSources.Normalize(book.Sources.Concat(sources));
        if (!merged.SequenceEqual(book.Sources))
        {
            UpdateDetails(command, book with { Sources = merged });
            AppendActivity(command, ActivityKind.Edited, book);
        }
        transaction.Commit();
        return true;
    }

    private void UpdateDetails(SqliteCommand command, Book book)
    {
        command.Parameters.Clear();
        command.CommandText = "UPDATE books SET details = $details WHERE id = $id";
        command.Parameters.AddWithValue("$details", WriteBook(book));
        command.Parameters.AddWithValue("$id", book.Id.ToString());
        command.ExecuteNonQuery();
    }

    public LitResImportResult ImportLitRes(IReadOnlyCollection<LitResBook> books)
    {
        if (books.Count == 0) return new(0, 0, 0, 0);
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT details FROM books";
        var byId = new Dictionary<string, Book>(StringComparer.Ordinal);
        var byName = new Dictionary<(string, string), List<Book>>();
        static string Key(string value) => Normalize(string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)));

        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                if (ReadBook(reader.GetString(0)) is not { } book) continue;
                if (book.LitResId is { } id) byId.TryAdd(id, book);
                else if (!string.IsNullOrWhiteSpace(book.Authors))
                {
                    var key = (Key(book.Title), Key(book.Authors));
                    if (!byName.TryGetValue(key, out var matches)) byName.Add(key, matches = []);
                    matches.Add(book);
                }
            }
        }

        int added = 0, linked = 0, unchanged = 0, ambiguous = 0, updatedCoversOnly = 0, updatedLinks = 0, updatedMetadata = 0, updatedStatuses = 0;
        static string Fill(string current, string incoming) => string.IsNullOrWhiteSpace(current) && !string.IsNullOrWhiteSpace(incoming) ? incoming : current;
        Book Enrich(Book book, LitResBook item)
        {
            var filled = book with
            {
                Tags = Fill(book.Tags, item.Tags), AgeRating = Fill(book.AgeRating, item.AgeRating),
                WrittenDate = Fill(book.WrittenDate, item.WrittenDate),
                SeriesNumber = string.IsNullOrWhiteSpace(book.Series) || string.Equals(book.Series.Trim(), item.Series.Trim(), StringComparison.OrdinalIgnoreCase)
                    ? Fill(book.SeriesNumber, item.SeriesNumber) : book.SeriesNumber,
                Genres = Fill(book.Genres, item.Genres), Series = Fill(book.Series, item.Series),
                Translators = Fill(book.Translators, item.Translators),
                Description = Fill(book.Description, item.Description), Isbn = Fill(book.Isbn, item.Isbn),
                Publisher = Fill(book.Publisher, item.Publisher), Language = Fill(book.Language, item.Language),
                Year = book.Year ?? item.Year, Pages = book.Pages ?? item.Pages
            };
            if (filled != book) updatedMetadata++;
            if (item.UpdateExistingStatus && item.Status is { } status && status != book.Status)
            {
                filled = filled with { Status = status };
                updatedStatuses++;
            }
            return filled;
        }
        var savedCovers = new List<string>();
        string? ApplyCover(LitResBook item, string? current = null)
        {
            if (!string.IsNullOrWhiteSpace(current) || string.IsNullOrWhiteSpace(item.CoverPath)) return current;
            savedCovers.Add(item.CoverPath);
            return item.CoverPath;
        }
        var seen = new HashSet<string>(StringComparer.Ordinal);
        Guid? batch = books.Select(b => b.Id).Distinct().Skip(1).Any() ? Guid.NewGuid() : null;
        var changedBooks = 0;
        var incoming = books.GroupBy(b => (Key(b.Title), Key(b.Authors), b.Format))
            .ToDictionary(g => g.Key, g => g.Select(b => b.Id).Distinct().Count());
        foreach (var item in books)
        {
            if (!seen.Add(item.Id)) continue;
            var key = (Key(item.Title), Key(item.Authors));
            if (byId.TryGetValue(item.Id, out var existing))
            {
                var sources = BookSources.Normalize(existing.Sources.Append("Литрес"));
                var cover = ApplyCover(item, existing.CoverPath);
                var url = string.IsNullOrWhiteSpace(item.PageUrl) ? existing.LitResUrl : item.PageUrl;
                if (url != existing.LitResUrl) updatedLinks++;
                var enriched = Enrich(existing, item);
                var sourceChanged = !sources.SequenceEqual(existing.Sources);
                if (!sourceChanged && enriched == existing && cover == existing.CoverPath && url == existing.LitResUrl) unchanged++;
                else
                {
                    var changed = enriched with { Sources = sources, CoverPath = cover, LitResUrl = url };
                    Save(command, changed);
                    RecordChanges(command, existing, changed, imported: true, batch);
                    changedBooks++;
                    if (sourceChanged) linked++;
                    else if (cover != existing.CoverPath && enriched == existing && url == existing.LitResUrl) updatedCoversOnly++;
                }
                continue;
            }

            if (key.Item2.Length > 0 && byName.TryGetValue(key, out var candidates))
            {
                var matches = candidates.Where(b => Key(b.EditionFormat) == Key(item.Format)
                    || (item.Format == "Электронная книга" && string.IsNullOrWhiteSpace(b.EditionFormat))).Take(2).ToArray();
                if (matches.Length > 1 || (matches.Length == 1 && incoming[(key.Item1, key.Item2, item.Format)] > 1))
                { ambiguous++; continue; }
                if (matches.Length == 1)
                {
                    var book = matches[0];
                    var changed = Enrich(book, item) with { LitResId = item.Id, LitResUrl = item.PageUrl ?? book.LitResUrl, CoverPath = ApplyCover(item, book.CoverPath), Sources = BookSources.Normalize(book.Sources.Append("Литрес")) };
                    Save(command, changed);
                    RecordChanges(command, book, changed, imported: true, batch);
                    changedBooks++;
                    candidates.Remove(book);
                    linked++;
                    continue;
                }
            }

            var imported = new Book { LitResId = item.Id, LitResUrl = item.PageUrl, Title = item.Title, Authors = item.Authors,
                 EditionFormat = item.Format, CoverPath = ApplyCover(item), Sources = ["Литрес"],
                 Tags = item.Tags, AgeRating = item.AgeRating, WrittenDate = item.WrittenDate, SeriesNumber = item.SeriesNumber,
                 Genres = item.Genres, Series = item.Series, Translators = item.Translators,
                 Description = item.Description, Isbn = item.Isbn, Publisher = item.Publisher, Language = item.Language, Year = item.Year, Pages = item.Pages,
                 Status = item.Status ?? ReadingStatus.Planned };
            Save(command, imported);
            RecordChanges(command, null, imported, imported: true, batch);
            changedBooks++;
            added++;
        }
        if (batch.HasValue && changedBooks > 0)
            AppendActivity(command, ActivityKind.ImportBatch, detail: $"Добавлено: {added} · Обновлено: {changedBooks - added}", batch: batch);
        transaction.Commit();
        return new(added, linked, unchanged, ambiguous) { UpdatedCoversOnly = updatedCoversOnly, UpdatedLinks = updatedLinks, UpdatedMetadata = updatedMetadata, UpdatedStatuses = updatedStatuses,
            SavedCovers = savedCovers.Count == 0 ? Array.Empty<string>() : savedCovers.ToArray() };
    }

    private string ResolvePath(string path) => portableRoot is null || path.Length == 0 ? path : PortablePaths.Resolve(portableRoot, path);

    private static Book MapPaths(Book book, Func<string, string> map) => book with
    {
        CoverPath = string.IsNullOrEmpty(book.CoverPath) ? book.CoverPath : map(book.CoverPath),
        Files = book.Files.Count == 0 ? book.Files : book.Files.Select(file => file with { Path = map(file.Path) }).ToArray()
    };

    private Book? ReadBook(string json)
    {
        var book = JsonSerializer.Deserialize<Book>(json);
        return book is null || portableRoot is null ? book : MapPaths(book, ResolvePath);
    }

    private string WriteBook(Book book) => JsonSerializer.Serialize(portableRoot is null ? book : MapPaths(book, path => PortablePaths.Store(portableRoot, path)));

    public void RelocatePaths(string oldRoot)
    {
        if (portableRoot is null) throw new InvalidOperationException("Не указана папка переносимого каталога.");
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT details FROM books";
        var books = new List<Book>();
        using (var reader = command.ExecuteReader())
            while (reader.Read())
                if (JsonSerializer.Deserialize<Book>(reader.GetString(0)) is { } book) books.Add(book);
        foreach (var book in books) UpdateDetails(command, MapPaths(book, path => PortablePaths.Rebase(oldRoot, portableRoot, path)));
        transaction.Commit();
    }

    public void Backup(string destination) => Backup(Open, destination);

    public int RestoreBackup(string source)
    {
        source = Path.GetFullPath(source);
        var live = new SqliteConnectionStringBuilder(connectionString).DataSource;
        if (string.Equals(source, live, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new InvalidDataException("Выберите резервную копию, а не текущую базу каталога.");

        var (books, activity) = ReadBackup(source);
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "DELETE FROM books";
        command.ExecuteNonQuery();
        foreach (var book in books) Save(command, book);
        if (activity is not null)
        {
            command.Parameters.Clear();
            command.CommandText = "DELETE FROM activity";
            command.ExecuteNonQuery();
            foreach (var item in activity) InsertActivity(command, item);
        }
        AppendActivity(command, ActivityKind.Restored, detail: books.Count.ToString(System.Globalization.CultureInfo.InvariantCulture));
        transaction.Commit();
        return books.Count;
    }

    private (List<Book>, List<LibraryActivity>?) ReadBackup(string source)
    {
        const string invalid = "Выбранный файл не является исправной резервной копией каталога VibeBooks.";
        try
        {
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = source, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
            connection.Open();
            using var transaction = connection.BeginTransaction(deferred: true);
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "PRAGMA trusted_schema = OFF";
            command.ExecuteNonQuery();
            command.CommandText = "PRAGMA user_version";
            var version = Convert.ToInt32(command.ExecuteScalar());
            if (version > SchemaVersion) throw new InvalidDataException("Копия создана более новой версией VibeBooks. Обновите программу и повторите восстановление.");
            if (version < 1) throw new InvalidDataException(invalid);
            command.CommandText = "SELECT count(*) FROM pragma_table_list WHERE schema = 'main' AND name = 'books' AND type = 'table'";
            if (Convert.ToInt32(command.ExecuteScalar()) != 1) throw new InvalidDataException(invalid);
            command.CommandText = "PRAGMA quick_check(1)";
            if (!Equals(command.ExecuteScalar(), "ok")) throw new InvalidDataException(invalid);
            command.CommandText = "SELECT id, title, authors, title_key, authors_key, isbn_key, status, details FROM main.books";
            using var reader = command.ExecuteReader();
            var books = new List<Book>();
            var ids = new HashSet<Guid>();
            while (reader.Read())
            {
                var book = JsonSerializer.Deserialize<Book>(reader.GetString(7));
                if (book is null || !Guid.TryParse(reader.GetString(0), out var id) || id == Guid.Empty || book.Id != id || !ids.Add(id) ||
                    string.IsNullOrWhiteSpace(book.Title) || book.Title != reader.GetString(1) || book.Authors != reader.GetString(2) ||
                    !Enum.IsDefined(book.Status) || (int)book.Status != reader.GetInt64(6) || book.Isbn is null ||
                    book.Sources is null || book.Sources.Any(s => s is null) || book.Files is null || book.Files.Any(f => f is null || string.IsNullOrWhiteSpace(f.Path)) ||
                     book.Tags is null || book.SeriesNumber is null || book.WrittenDate is null || book.AgeRating is null ||
                     book.Genres is null || book.Translators is null || book.EditionFormat is null || book.Shelves is null || book.Shelves.Any(s => s is null))
                    throw new InvalidDataException(invalid);
                // Relative paths belong to the destination data folder, not the folder containing the backup.
                books.Add(portableRoot is null ? book : MapPaths(book, ResolvePath));
            }
            reader.Close();
            if (version == 1) return (books, null);
            command.CommandText = $"SELECT id, at_ms, kind, book_id, title, authors, detail, status, {(version == 2 ? "NULL" : "batch_id")}, 0 FROM main.activity ORDER BY id";
            return (books, ReadActivity(command));
        }
        catch (Exception error) when (error is SqliteException or JsonException or ArgumentException or InvalidOperationException)
        {
            throw new InvalidDataException(invalid, error);
        }
    }

    public static void CopyDatabase(string source, string destination) => Backup(() =>
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = source, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        try { connection.Open(); return connection; }
        catch { connection.Dispose(); throw; }
    }, destination);

    private static void Backup(Func<SqliteConnection> open, string destination)
    {
        destination = Path.GetFullPath(destination);
        var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var source = open())
            using (var target = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = temporary, Pooling = false }.ToString()))
            {
                target.Open();
                source.BackupDatabase(target);
            }
            File.Move(temporary, destination); // Never overwrite any existing file, including the live catalog.
        }
        finally { File.Delete(temporary); }
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(connectionString);
        try { connection.Open(); return connection; }
        catch { connection.Dispose(); throw; }
    }

    private static string Normalize(string value) => value.Normalize(NormalizationForm.FormC).ToUpperInvariant().Replace('Ё', 'Е');
}
