using System.Collections.Concurrent;
using System.IO;
using VibeBooks.Core;
using VibeBooks.Metadata;

namespace VibeBooks.App;

internal static class LitResImportService
{
    public static async Task<LitResImportResult> ImportAsync(ICatalog catalog, LitResBook[] selection, IProgress<int> progress,
        bool fetchDetails = false, bool updateExistingStatuses = false, LitResImportFields fields = LitResImportFields.All)
    {
        var staged = new ConcurrentBag<string>();
        var retained = new HashSet<string>(StringComparer.Ordinal);
        var prepared = new LitResBook[selection.Length];
        int processed = 0, failed = 0;
        const LitResImportFields detailFields = LitResImportFields.Description | LitResImportFields.Isbn | LitResImportFields.Publisher
            | LitResImportFields.Language | LitResImportFields.Year | LitResImportFields.Pages
            | LitResImportFields.Genres | LitResImportFields.Series | LitResImportFields.Translators
            | LitResImportFields.Tags | LitResImportFields.AgeRating | LitResImportFields.SeriesNumber | LitResImportFields.WrittenDate;
        var lookup = fetchDetails && (fields & detailFields) != 0 ? new LitResLinkLookup() : null;
        var downloadCover = fields.HasFlag(LitResImportFields.Cover);
        try
        {
            await Parallel.ForEachAsync(Enumerable.Range(0, selection.Length), new ParallelOptions { MaxDegreeOfParallelism = 4 }, async (i, _) =>
            {
                var book = selection[i];
                if (lookup is not null && await lookup.ReadDetailsAsync(book).ConfigureAwait(false) is { } details)
                    book = details with { Authors = details.Authors.Length == 0 ? book.Authors : details.Authors, Status = book.Status };
                string? path = null;
                try
                {
                    if (downloadCover && await LitResCoverSource.DownloadAsync(book).ConfigureAwait(false) is { } data)
                    {
                        path = Covers.Store(data);
                        staged.Add(path);
                    }
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException or FormatException or ArgumentException or System.Runtime.InteropServices.COMException) { }
                if (downloadCover && path is null) Interlocked.Increment(ref failed);
                prepared[i] = fields.Apply(book with { CoverPath = path, UpdateExistingStatus = updateExistingStatuses });
                progress.Report(Interlocked.Increment(ref processed));
            }).ConfigureAwait(false);
            var result = catalog.ImportLitRes(prepared);
            retained.UnionWith(result.SavedCovers);
            return result with { CoverFailures = failed };
        }
        finally
        {
            foreach (var path in staged)
                if (!retained.Contains(path)) Covers.Remove(path);
        }
    }
}
