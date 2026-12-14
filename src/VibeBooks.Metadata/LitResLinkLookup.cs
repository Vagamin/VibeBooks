using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using VibeBooks.Core;

namespace VibeBooks.Metadata;

public sealed record LitResLinkResult(IReadOnlyList<LitResBook> Books, IReadOnlyList<int> InvalidLines, IReadOnlyList<int> FailedLines);

public sealed partial class LitResLinkLookup
{
    public const int MaxLinks = 100;
    private const int MaxPageBytes = 8_000_000;
    private static readonly HttpClient anonymous = new(new HttpClientHandler { UseCookies = false, AllowAutoRedirect = false });
    private readonly HttpClient http;

    public LitResLinkLookup() : this(anonymous) { }
    public LitResLinkLookup(HttpClient http) => this.http = http;

    public Task<LitResBook?> ReadDetailsAsync(LitResBook book, CancellationToken cancellationToken = default) =>
        LitResPage.GetBookUrl(book.PageUrl, book.Id) is { } url
            ? ReadOneAsync(url, book.Id, book.Format, cancellationToken)
            : Task.FromResult<LitResBook?>(null);

    public async Task<LitResLinkResult> ReadAsync(string text, CancellationToken cancellationToken)
    {
        var lines = text.ReplaceLineEndings("\n").Split('\n');
        if (lines.Count(line => !string.IsNullOrWhiteSpace(line)) > MaxLinks)
            throw new ArgumentException($"За один раз можно проверить до {MaxLinks} ссылок.");

        var invalid = new List<int>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var targets = new List<(int Line, Uri Url, string Id, string Format)>();
        for (int i = 0; i < lines.Length; i++)
        {
            var line = lines[i].Trim();
            if (line.Length == 0) continue;
            if (!Uri.TryCreate(line, UriKind.Absolute, out var url) || !LitResPage.TryIdentify(url, out var id, out var format))
            { invalid.Add(i + 1); continue; }
            if (seen.Add(id)) targets.Add((i + 1, LitResPage.CleanBookUrl(url!), id, format));
        }

        using var gate = new SemaphoreSlim(3);
        var results = await Task.WhenAll(targets.Select(async target =>
        {
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try { return await ReadOneAsync(target.Url, target.Id, target.Format, cancellationToken).ConfigureAwait(false); }
            finally { gate.Release(); }
        })).ConfigureAwait(false);
        return new(results.OfType<LitResBook>().ToArray(), invalid,
            targets.Where((_, i) => results[i] is null).Select(target => target.Line).ToArray());
    }

    private async Task<LitResBook?> ReadOneAsync(Uri url, string id, string format, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            for (int hop = 0; hop < 4; hop++)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
                if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308 && response.Headers.Location is { } location)
                {
                    if (!Uri.TryCreate(url, location, out var next) || !LitResPage.TryIdentify(next, out var nextId, out var nextFormat)
                        || nextId != id || nextFormat != format) return null;
                    url = LitResPage.CleanBookUrl(next);
                    continue;
                }
                if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > MaxPageBytes) return null;
                using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
                using var buffer = new MemoryStream();
                var chunk = new byte[32768];
                int count;
                while ((count = await stream.ReadAsync(chunk, timeout.Token).ConfigureAwait(false)) > 0)
                {
                    if (buffer.Length + count > MaxPageBytes) return null;
                    buffer.Write(chunk, 0, count);
                }
                var book = Parse(Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length), id, format);
                return book is null ? null : book with { PageUrl = book.PageUrl ?? url.AbsoluteUri };
            }
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested && error is HttpRequestException or IOException or OperationCanceledException) { }
        return null;
    }

    private static LitResBook? Parse(string html, string id, string format)
    {
        LitResBook? best = null;
        foreach (Match script in StructuredData().Matches(html))
        {
            try
            {
                using var document = JsonDocument.Parse(script.Groups[1].Value);
                var item = document.RootElement;
                if (Text(item, "@type") is not ("Book" or "Audiobook" or "Product") || Text(item, "name") is not { Length: > 0 and <= 500 } title)
                    continue;
                var canonical = Text(item, "url");
                var page = LitResPage.GetBookUrl(canonical, id);
                if (canonical is not null && page is null) continue;
                best ??= new(id, title, "", format);
                var authors = best.Authors;
                if (item.TryGetProperty("author", out var author))
                {
                    var names = author.ValueKind == JsonValueKind.Array ? author.EnumerateArray().Select(Name) : [Name(author)];
                    var value = string.Join(", ", names.Where(n => !string.IsNullOrEmpty(n)).Distinct().Take(20));
                    if (authors.Length == 0 && value.Length is > 0 and <= 500) authors = value;
                }
                var description = PlainText(Text(item, "description"));
                var date = Text(item, "datePublished");
                var isbn = Text(item, "isbn");
                var publisher = item.TryGetProperty("publisher", out var p) ? Name(p) : null;
                best = best with
                {
                    Authors = authors,
                    CoverUrl = best.CoverUrl ?? LitResCoverSource.Validate(Text(item, "image"), id),
                    PageUrl = best.PageUrl ?? page?.AbsoluteUri,
                    Description = best.Description.Length > 0 ? best.Description : description,
                    Isbn = Prefer(best.Isbn, isbn, 40),
                    Publisher = Prefer(best.Publisher, publisher, 300),
                    Language = Prefer(best.Language, Text(item, "inLanguage"), 60),
                    Year = best.Year ?? (date is { Length: >= 4 } && int.TryParse(date.AsSpan(0, 4), NumberStyles.None, CultureInfo.InvariantCulture, out var year)
                        && year is > 0 and <= 9999 ? year : null),
                    Pages = best.Pages ?? Integer(item, "numberOfPages")
                };
            }
            catch (JsonException) { }
        }
        return best;
    }

    private static string Prefer(string current, string? value, int max) => current.Length == 0 && value is { Length: > 0 } && value.Length <= max ? value : current;
    private static int? Integer(JsonElement item, string key) => item.TryGetProperty(key, out var value)
        && int.TryParse(value.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 0 ? number : null;
    private static string PlainText(string? text)
    {
        if (text is null) return "";
        var decoded = WebUtility.HtmlDecode(text);
        decoded = Regex.Replace(decoded, @"</p\s*>|<br\s*/?>", "\n", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking);
        decoded = Regex.Replace(decoded, @"<[^>]+>", "", RegexOptions.NonBacktracking).Trim();
        return decoded.Length <= 16000 ? decoded : decoded[..16000].TrimEnd();
    }

    private static string? Name(JsonElement element) => element.ValueKind == JsonValueKind.String ? element.GetString()?.Trim() : Text(element, "name");
    private static string? Text(JsonElement element, string key) => element.ValueKind == JsonValueKind.Object &&
        element.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()?.Trim() : null;

    [GeneratedRegex("""<script\b[^>]*\btype\s*=\s*["']application/ld\+json["'][^>]*>(.*?)</script\s*>""", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.NonBacktracking)]
    private static partial Regex StructuredData();
}
