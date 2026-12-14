namespace VibeBooks.Core;

public enum ActivityKind
{
    Added = 1, Imported, StatusChanged, AttachmentAdded, AttachmentRemoved, Edited, Deleted, Restored, ImportBatch, AttachmentRelinked
}

public sealed record LibraryActivity(long Id, DateTimeOffset At, ActivityKind Kind, Guid? BookId,
    string Title, string Authors, string Detail, ReadingStatus? Status)
{
    public Guid? BatchId { get; init; }
    public bool CanOpenCard { get; init; } = BookId.HasValue && Kind != ActivityKind.Deleted;
}

public enum HistoryMetric { Finished, Added, Attachments }
public sealed record HistoryQuery(ActivityKind? Kind = null, long Before = long.MaxValue, int Limit = 100,
    DateTimeOffset? From = null, DateTimeOffset? Until = null, HistoryMetric? Metric = null, Guid? Batch = null);
public sealed record HistorySummary(int Finished, int Added, int Attachments);
