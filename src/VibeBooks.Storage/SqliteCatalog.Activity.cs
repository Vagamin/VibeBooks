using Microsoft.Data.Sqlite;
using VibeBooks.Core;

namespace VibeBooks.Storage;

public sealed partial class SqliteCatalog
{
    public IReadOnlyList<LibraryActivity> GetActivity(ActivityKind? kind = null, long before = long.MaxValue, int limit = 100) =>
        QueryActivity(new(kind, before, limit), grouped: false);

    public IReadOnlyList<LibraryActivity> GetHistory(HistoryQuery query) => QueryActivity(query, grouped: true);

    private IReadOnlyList<LibraryActivity> QueryActivity(HistoryQuery query, bool grouped)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        var where = "id < $before";
        command.Parameters.AddWithValue("$before", query.Before);
        if (query.Kind is { } kind)
        {
            where += grouped && kind == ActivityKind.Imported ? " AND kind IN ($kind, $batchKind)" : " AND kind = $kind";
            command.Parameters.AddWithValue("$kind", (int)kind);
        }
        if (query.Batch is { } batch)
        {
            where += " AND batch_id = $batch AND kind <> $batchKind";
            command.Parameters.AddWithValue("$batch", batch.ToString());
        }
        else if (grouped && query.Metric is null && (query.Kind is null or ActivityKind.Imported))
            where += " AND (batch_id IS NULL OR kind = $batchKind)";
        command.Parameters.AddWithValue("$batchKind", (int)ActivityKind.ImportBatch);
        if (query.From is { } from) { where += " AND at_ms >= $from"; command.Parameters.AddWithValue("$from", from.ToUnixTimeMilliseconds()); }
        if (query.Until is { } until) { where += " AND at_ms < $until"; command.Parameters.AddWithValue("$until", until.ToUnixTimeMilliseconds()); }
        if (query.Metric is { } metric) where += " AND (" + MetricClause(metric) + ")";
        command.CommandText = "SELECT id, at_ms, kind, book_id, title, authors, detail, status, batch_id, " +
            "EXISTS(SELECT 1 FROM books WHERE books.id = activity.book_id) FROM activity WHERE " + where + " ORDER BY id DESC LIMIT $limit";
        command.Parameters.AddWithValue("$limit", Math.Clamp(query.Limit, 1, 200));
        return ReadActivity(command);
    }

    private static string MetricClause(HistoryMetric metric) => metric switch
    {
        HistoryMetric.Finished => $"kind = {(int)ActivityKind.StatusChanged} AND status = {(int)ReadingStatus.Finished} AND detail = ''",
        HistoryMetric.Added => $"kind IN ({(int)ActivityKind.Added}, {(int)ActivityKind.Imported})",
        HistoryMetric.Attachments => $"kind = {(int)ActivityKind.AttachmentAdded}",
        _ => throw new ArgumentOutOfRangeException(nameof(metric))
    };

    public HistorySummary GetHistorySummary(DateTimeOffset from, DateTimeOffset until)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT " + string.Join(", ", Enum.GetValues<HistoryMetric>().Select(m => $"count(*) FILTER (WHERE {MetricClause(m)})")) +
            " FROM activity WHERE at_ms >= $from AND at_ms < $until";
        command.Parameters.AddWithValue("$from", from.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$until", until.ToUnixTimeMilliseconds());
        using var reader = command.ExecuteReader();
        reader.Read();
        return new(reader.GetInt32(0), reader.GetInt32(1), reader.GetInt32(2));
    }

    private static List<LibraryActivity> ReadActivity(SqliteCommand command)
    {
        using var reader = command.ExecuteReader();
        var result = new List<LibraryActivity>();
        while (reader.Read())
        {
            var kind = (ActivityKind)reader.GetInt32(2);
            var status = reader.IsDBNull(7) ? (ReadingStatus?)null : (ReadingStatus)reader.GetInt32(7);
            Guid? bookId = null;
            if (!reader.IsDBNull(3))
            {
                if (!Guid.TryParse(reader.GetString(3), out var id)) throw new InvalidDataException("Некорректная запись истории.");
                bookId = id;
            }
            if (!Enum.IsDefined(kind) || (status.HasValue && !Enum.IsDefined(status.Value))) throw new InvalidDataException("Некорректная запись истории.");
            var eventId = reader.GetInt64(0);
            if (eventId <= 0 || eventId == long.MaxValue) throw new InvalidDataException("Некорректная запись истории.");
            Guid? batch = null;
            if (!reader.IsDBNull(8))
            {
                if (!Guid.TryParse(reader.GetString(8), out var id)) throw new InvalidDataException("Некорректная группа истории.");
                batch = id;
            }
            result.Add(new(eventId, DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(1)), kind, bookId,
                reader.GetString(4), reader.GetString(5), reader.GetString(6), status)
            {
                BatchId = batch,
                CanOpenCard = kind != ActivityKind.Deleted && reader.GetBoolean(9)
            });
        }
        return result;
    }

    private Book? FindBook(SqliteCommand command, Guid id)
    {
        command.Parameters.Clear();
        command.CommandText = "SELECT details FROM books WHERE id = $id";
        command.Parameters.AddWithValue("$id", id.ToString());
        return command.ExecuteScalar() is string json ? ReadBook(json) : null;
    }

    private static void AppendActivity(SqliteCommand command, ActivityKind kind, Book? book = null, string detail = "", ReadingStatus? status = null, Guid? batch = null) =>
        InsertActivity(command, new(0, DateTimeOffset.UtcNow, kind, book?.Id, book?.Title.Trim() ?? "", book?.Authors ?? "", detail, status) { BatchId = batch });

    private static void InsertActivity(SqliteCommand command, LibraryActivity item)
    {
        command.Parameters.Clear();
        command.CommandText = "INSERT INTO activity (id, at_ms, kind, book_id, title, authors, detail, status, batch_id) VALUES ($event, $at, $kind, $book, $title, $authors, $detail, $status, $batch)";
        command.Parameters.AddWithValue("$batch", (object?)item.BatchId?.ToString() ?? DBNull.Value);
        command.Parameters.AddWithValue("$event", item.Id == 0 ? DBNull.Value : item.Id);
        command.Parameters.AddWithValue("$at", item.At.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$kind", (int)item.Kind);
        command.Parameters.AddWithValue("$book", (object?)item.BookId?.ToString() ?? DBNull.Value);
        command.Parameters.AddWithValue("$title", item.Title);
        command.Parameters.AddWithValue("$authors", item.Authors);
        command.Parameters.AddWithValue("$detail", item.Detail);
        command.Parameters.AddWithValue("$status", item.Status is { } status ? (object)(int)status : DBNull.Value);
        command.ExecuteNonQuery();
    }

    private static void RecordChanges(SqliteCommand command, Book? previous, Book book, bool imported, Guid? batch = null)
    {
        var detail = imported ? "Литрес" : "";
        if (previous is null)
            AppendActivity(command, imported ? ActivityKind.Imported : ActivityKind.Added, book, detail, batch: batch);
        else
        {
            var current = book with { Status = previous.Status, Files = previous.Files, Title = book.Title.Trim(), Sources = BookSources.Normalize(book.Sources) };
            if (current with { Sources = previous.Sources, Shelves = previous.Shelves } != previous || !current.Sources.SequenceEqual(previous.Sources) ||
                !BookSources.Normalize(current.Shelves).SequenceEqual(previous.Shelves))
                AppendActivity(command, ActivityKind.Edited, book, detail, batch: batch);
        }

        if ((previous?.Status ?? ReadingStatus.Planned) != book.Status)
            AppendActivity(command, ActivityKind.StatusChanged, book, detail, book.Status, batch);

        var oldFiles = previous?.Files ?? [];
        foreach (var file in book.Files.Except(oldFiles))
            AppendActivity(command, ActivityKind.AttachmentAdded, book, file.Name);
        foreach (var file in oldFiles.Except(book.Files))
            AppendActivity(command, ActivityKind.AttachmentRemoved, book, file.Name);
    }
}
