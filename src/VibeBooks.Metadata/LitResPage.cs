using System.Text.Json;
using System.Text.RegularExpressions;
using VibeBooks.Core;

namespace VibeBooks.Metadata;

public static partial class LitResPage
{
    public const string PurchasesUrl = "https://www.litres.ru/my-books/purchased/";
    public const string ReadingUrl = "https://www.litres.ru/my-books/read-and-listen/";
    public const string FinishedUrl = "https://www.litres.ru/my-books/finished/";

    public static bool IsLitRes(Uri? url) => url is { Scheme: "https", IsDefaultPort: true, UserInfo.Length: 0 }
        && (url.Host == "www.litres.ru" || url.Host == "litres.ru");

    public static bool IsCollectable(Uri? url) => ShelfPath(url) is "/my-books/purchased" or "/my-books/read-and-listen" or "/my-books/finished";

    private static string? ShelfPath(Uri? url) => IsLitRes(url) ? url!.AbsolutePath.TrimEnd('/') : null;

    public const string ReadCardsScript = """
        (() => {
            if (location.protocol !== 'https:' || !['www.litres.ru', 'litres.ru'].includes(location.host)
                || !['/my-books/purchased', '/my-books/read-and-listen', '/my-books/finished'].includes(location.pathname.replace(/\/$/, ''))) return [];
            const root = document.querySelector('main');
            if (!root) return [];
            const text = element => (element?.textContent ?? '').replace(/\s+/g, ' ').trim();
            const records = [];
            for (const card of root.querySelectorAll('[data-testid="art__wrapper"]')) {
                const title = card.querySelector('[data-testid="art__title"]');
                if (!title || !card.getClientRects().length) continue;
                const url = title.closest('a[href]')?.href ?? card.querySelector('a[href*="/book/"], a[href*="/audiobook/"]')?.href;
                const authors = [...card.querySelectorAll('[data-testid="art__authorName--link"]')].map(text).filter(Boolean);
                records.push({ Url: url, Id: card.getAttribute('data-art-id'), Title: text(title), Authors: [...new Set(authors)].join(', ') });
                if (records.length >= 10000) break;
            }
            return records;
        })()
        """;

    public static IReadOnlyList<LitResBook> ParseCards(string json, Uri? shelf = null)
    {
        if (json.Length > 12_000_000) throw new InvalidDataException("На странице слишком много данных. Откройте меньшую часть списка.");
        var cards = JsonSerializer.Deserialize<Card[]>(json) ?? [];
        var books = new Dictionary<string, LitResBook>(StringComparer.Ordinal);
        ReadingStatus? status = ShelfPath(shelf) switch
        {
            "/my-books/read-and-listen" => ReadingStatus.Reading,
            "/my-books/finished" => ReadingStatus.Finished,
            _ => null
        };
        foreach (var card in cards.Take(10_000))
        {
            if (card?.Title?.Trim() is not { Length: > 0 and <= 500 } title
                || !Uri.TryCreate(card.Url, UriKind.Absolute, out var url) || !IsLitRes(url)) continue;
            if (!TryIdentify(url, out var id, out var format)) continue;
            if (!string.IsNullOrEmpty(card.Id) && card.Id != id) continue;
            var authors = card.Authors?.Trim() ?? "";
            if (authors.Length > 500) authors = "";
            var book = new LitResBook(id, title, authors, format) { PageUrl = CleanBookUrl(url).AbsoluteUri, Status = status };
            if (!books.TryGetValue(id, out var previous) || previous.Authors.Length == 0) books[id] = book;
        }
        return books.Values.ToArray();
    }

    public static LitResBook MergeCard(LitResBook previous, LitResBook next) => next with
    {
        Authors = next.Authors.Length == 0 ? previous.Authors : next.Authors,
        Status = previous.Status == ReadingStatus.Finished ? previous.Status : next.Status ?? previous.Status
    };

    internal static Uri CleanBookUrl(Uri url) => new UriBuilder(url) { Host = "www.litres.ru", Query = "", Fragment = "" }.Uri;

    public static Uri? GetBookUrl(string? value, string? id) => Uri.TryCreate(value, UriKind.Absolute, out var url)
        && TryIdentify(url, out var found, out _) && found == id ? CleanBookUrl(url) : null;

    internal static bool TryIdentify(Uri? url, out string id, out string format)
    {
        id = format = "";
        if (!IsLitRes(url)) return false;
        var match = BookPath().Match(url!.AbsolutePath);
        if (!match.Success) return false;
        id = match.Groups[2].Value;
        format = match.Groups[1].Value == "book" ? "Электронная книга" : "Аудиокнига";
        return true;
    }

    [GeneratedRegex(@"^/(book|audiobook)/(?:[^/]+/)*[^/]*-([1-9][0-9]{0,14})/?$")]
    private static partial Regex BookPath();

    private sealed record Card(string? Url, string? Id, string? Title, string? Authors);
}
