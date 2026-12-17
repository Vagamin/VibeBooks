namespace VibeBooks.Core;

public enum ReadingStatus { Planned = 0, Reading = 1, Finished = 2 }

public sealed record Book
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public string Title { get; init; } = "";
    public string Authors { get; init; } = "";
    public string OriginalTitle { get; init; } = "";
    public string Translators { get; init; } = "";
    public string Series { get; init; } = "";
    public string Tags { get; init; } = "";
    public string AgeRating { get; init; } = "";
    public string SeriesNumber { get; init; } = "";
    public string WrittenDate { get; init; } = "";
    public string Genres { get; init; } = "";
    public string Description { get; init; } = "";
    public string Isbn { get; init; } = "";
    public string Publisher { get; init; } = "";
    public string Language { get; init; } = "";
    public string EditionFormat { get; init; } = "";
    public int? Year { get; init; }
    public int? Pages { get; init; }
    public ReadingStatus Status { get; init; }
    public int? Rating { get; init; }
    public string Location { get; init; } = "";
    public string Notes { get; init; } = "";
    public string? CoverPath { get; init; }
    public IReadOnlyList<BookFile> Files { get; init; } = [];
    public IReadOnlyList<string> Sources { get; init; } = [];
    public IReadOnlyList<string> Shelves { get; init; } = [];
    public string? LitResId { get; init; }
    public string? LitResUrl { get; init; }
}

public static class BookSources
{
    public static string[] Normalize(IEnumerable<string> values) => values.Select(value => value.Trim())
        .Where(value => value.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
}

public sealed record BookFile(Guid Id, string Path)
{
    public bool IsFolder { get; init; }
    public string Name
    {
        get
        {
            var name = System.IO.Path.GetFileName(IsFolder ? System.IO.Path.TrimEndingDirectorySeparator(Path) : Path);
            return IsFolder && name.Length == 0 ? Path : name;
        }
    }
}

public sealed record BookListItem(Guid Id, string Title, string Authors, ReadingStatus Status, string? CoverPath = null, string Genres = "")
{
    public string Series { get; init; } = string.Empty;
    public string SeriesNumber { get; init; } = string.Empty;
    public IReadOnlyList<string> Shelves { get; init; } = [];
    public int? Pages { get; init; }
}

public sealed record CatalogAttachment(Guid BookId, string BookTitle, BookFile File);
public sealed record AttachmentRepair(CatalogAttachment Attachment, string NewPath);

public sealed record CatalogStatistics(int Total, int WithFiles, int Planned, int Reading, int Finished);

public interface ICatalog
{
    IReadOnlyList<BookListItem> Search(string query, ReadingStatus? status = null, bool withFiles = false);
    IReadOnlyList<string> GetGenreFields();
    IReadOnlyList<string> GetShelves() => [];
    int Count();
    CatalogStatistics GetStatistics();
    Book? Get(Guid id);
    void Save(Book book);
    void Delete(Guid id);
    void DeleteMany(IReadOnlyCollection<Guid> ids);
    bool AddSources(Guid id, IReadOnlyCollection<string> sources);
    LitResImportResult ImportLitRes(IReadOnlyCollection<LitResBook> books);
    void Backup(string destination);
    int RestoreBackup(string source);
    IReadOnlyList<LibraryActivity> GetActivity(ActivityKind? kind = null, long before = long.MaxValue, int limit = 100);
    IReadOnlyList<CatalogAttachment> GetAttachments() => [];
    int RepairAttachments(IReadOnlyCollection<AttachmentRepair> repairs) => throw new NotSupportedException();
    IReadOnlyList<LibraryActivity> GetHistory(HistoryQuery query) => GetActivity(query.Kind, query.Before, query.Limit);
    HistorySummary GetHistorySummary(DateTimeOffset from, DateTimeOffset until) => new(0, 0, 0);
}
