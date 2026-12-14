using System.Text.RegularExpressions;
using VibeBooks.Core;

namespace VibeBooks.Metadata;

public static partial class LitResCoverSource
{
    private const int MaxBytes = 8 * 1024 * 1024;
    private static readonly HttpClient Http = new(new HttpClientHandler { UseCookies = false, AllowAutoRedirect = false });

    public static Uri? Validate(string? value, string id)
    {
        if (!IdPattern().IsMatch(id) || !Uri.TryCreate(value, UriKind.Absolute, out var url) ||
            url is not { Scheme: "https", Host: "cdn.litres.ru", UserInfo.Length: 0, IsDefaultPort: true }) return null;
        return url.AbsolutePath == $"/pub/c/cover/{id}.jpg" || url.AbsolutePath == $"/pub/c/cover/{id}.png"
            ? new Uri(url.GetLeftPart(UriPartial.Path)) : null;
    }

    public static async Task<byte[]?> DownloadAsync(LitResBook book)
    {
        if (!IdPattern().IsMatch(book.Id)) return null;
        var preferred = Validate(book.CoverUrl?.AbsoluteUri, book.Id);
        var compact = preferred is null ? null : new Uri(preferred.AbsoluteUri.Replace("/cover/", "/cover_415/", StringComparison.Ordinal));
        var urls = new[] { compact, new Uri($"https://cdn.litres.ru/pub/c/cover_415/{book.Id}.jpg"),
            new Uri($"https://cdn.litres.ru/pub/c/cover_415/{book.Id}.png"), preferred, new Uri($"https://cdn.litres.ru/pub/c/cover/{book.Id}.jpg"),
            new Uri($"https://cdn.litres.ru/pub/c/cover/{book.Id}.png") };
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        foreach (var url in urls.OfType<Uri>().Distinct())
        {
            try
            {
                using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > MaxBytes ||
                    response.Content.Headers.ContentType?.MediaType is not ("image/jpeg" or "image/png")) continue;
                using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
                using var buffer = new MemoryStream();
                var block = new byte[32768];
                int count;
                while ((count = await stream.ReadAsync(block, timeout.Token).ConfigureAwait(false)) > 0)
                {
                    if (buffer.Length + count > MaxBytes) break;
                    buffer.Write(block, 0, count);
                }
                if (count == 0 && buffer.Length > 0) return buffer.ToArray();
            }
            catch (Exception error) when (error is HttpRequestException or IOException or OperationCanceledException)
            { if (timeout.IsCancellationRequested) break; }
        }
        return null;
    }

    [GeneratedRegex(@"\A[1-9][0-9]{0,14}\z")]
    private static partial Regex IdPattern();
}
