namespace VibeBooks.Core;

public sealed record LitResBook(string Id, string Title, string Authors, string Format)
{
    public string Tags { get; init; } = "";
    public string AgeRating { get; init; } = "";
    public string SeriesNumber { get; init; } = "";
    public string WrittenDate { get; init; } = "";
    public string Genres { get; init; } = "";
    public string Series { get; init; } = "";
    public string Translators { get; init; } = "";
    public string Description { get; init; } = "";
    public string Isbn { get; init; } = "";
    public string Publisher { get; init; } = "";
    public string Language { get; init; } = "";
    public int? Year { get; init; }
    public int? Pages { get; init; }
    public Uri? CoverUrl { get; init; }
    public string? PageUrl { get; init; }
    public string? CoverPath { get; init; }
    public ReadingStatus? Status { get; init; }
    public bool UpdateExistingStatus { get; init; }
}

public sealed record LitResImportResult(int Added, int Linked, int Unchanged, int Ambiguous)
{
    public IReadOnlyList<string> SavedCovers { get; init; } = Array.Empty<string>();
    public int CoverFailures { get; init; }
    public int UpdatedCoversOnly { get; init; }
    public int UpdatedMetadata { get; init; }
    public int UpdatedLinks { get; init; }
    public int UpdatedStatuses { get; init; }
    public bool CatalogChanged => Added + Linked + SavedCovers.Count + UpdatedLinks + UpdatedMetadata + UpdatedStatuses > 0;
}
