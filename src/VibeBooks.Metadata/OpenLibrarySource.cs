using System.Text.Json;
using VibeBooks.Core;

namespace VibeBooks.Metadata;

public sealed class OpenLibrarySource(HttpClient http) : IMetadataSource
{
    public string Id => "openlibrary";
    public string Name => "Open Library";

    public async Task<IReadOnlyList<MetadataMatch>> SearchAsync(MetadataField field, string query, CancellationToken cancellationToken)
    {
        var parameter = field switch
        {
            MetadataField.Title => "title",
            MetadataField.Author => "author",
            MetadataField.Isbn => "isbn",
            _ => throw new ArgumentOutOfRangeException(nameof(field))
        };
        query = query.Trim();
        if (field == MetadataField.Isbn)
        {
            query = string.Concat(query.Where(c => !char.IsWhiteSpace(c) && c != '-')).ToUpperInvariant();
            if (query.Length is not (10 or 13) || !query[..^1].All(char.IsAsciiDigit)
                || !(char.IsAsciiDigit(query[^1]) || (query.Length == 10 && query[^1] == 'X')))
                throw new ArgumentException("Введите ISBN из 10 или 13 символов.");
        }
        if (query.Length == 0) return [];

        // Search results are works, not editions. Don't mix edition fields from aggregate arrays.
        var url = field == MetadataField.Isbn
            ? $"https://openlibrary.org/isbn/{Uri.EscapeDataString(query)}.json"
            : $"https://openlibrary.org/search.json?{parameter}={Uri.EscapeDataString(query)}&fields=title,author_name&limit=20";
        using var response = await http.GetAsync(url, cancellationToken);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return [];
        response.EnsureSuccessStatusCode();
        using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
        var root = json.RootElement;

        if (field == MetadataField.Isbn)
        {
            var title = Text(root, "title");
            if (title.Length == 0) return [];
            var date = Text(root, "publish_date");
            var year = date.Split([' ', ',', '-', '.'], StringSplitOptions.RemoveEmptyEntries)
                .FirstOrDefault(part => part.Length == 4 && part.All(char.IsAsciiDigit));
            return [new(title, "", query, string.Join(", ", Strings(root, "publishers")), int.TryParse(year, out var value) && value > 0 ? value : null)];
        }

        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("docs", out var docs) || docs.ValueKind != JsonValueKind.Array) return [];
        return docs.EnumerateArray().Select(work => new MetadataMatch(Text(work, "title"), string.Join(", ", Strings(work, "author_name"))))
            .Where(match => match.Title.Length != 0).ToArray();
    }

    private static string Text(JsonElement element, string key) => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String
        ? value.GetString()?.Trim() ?? "" : "";

    private static IEnumerable<string> Strings(JsonElement element, string key) => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.Array
        ? value.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString()?.Trim() ?? "").Where(text => text.Length != 0) : [];
}
