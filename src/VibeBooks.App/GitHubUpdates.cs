using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace VibeBooks.App;

internal static class GitHubUpdates
{
    internal const string Asset = "VibeBooks-win-x64.exe";
    internal const string Repository = "Vagamin/VibeBooks";
    internal const string Releases = "https://github.com/" + Repository + "/releases";
    internal const string ApplyArgument = "--apply-portable-update";
    private const long MaxBytes = 200L * 1024 * 1024;
    internal static Version Current { get; } = new(typeof(App).Assembly.GetName().Version!.ToString(3));
#if PORTABLE_RELEASE
    internal static bool CanInstall => Environment.ProcessPath is not null;
#else
    internal static bool CanInstall => false;
#endif
    private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        DefaultRequestHeaders = { { "User-Agent", $"VibeBooks/{Current}" }, { "Accept", "application/vnd.github+json" } }
    };

    internal sealed record Release(Version Version, Uri Download, long Size, string Digest, string Notes)
    {
        public string Page => $"{Releases}/tag/{Uri.EscapeDataString(Download.Segments[^2].TrimEnd('/'))}";
    }

    internal static async Task<Release?> CheckAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var response = await Http.GetAsync($"https://api.github.com/repos/{Repository}/releases/latest", timeout.Token);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(timeout.Token));
        return Parse(document.RootElement, Current);
    }

    internal static Release? Parse(JsonElement release, Version current)
    {
        var tag = release.GetProperty("tag_name").GetString();
        if (release.GetProperty("draft").GetBoolean() || release.GetProperty("prerelease").GetBoolean() ||
            tag is null || !Version.TryParse(tag.TrimStart('v'), out var version) || version.Build < 0 || version.Revision >= 0 || version <= current)
            return null;
        var expected = $"{Releases}/download/{tag}/{Asset}";
        foreach (var asset in release.GetProperty("assets").EnumerateArray())
        {
            if (asset.GetProperty("name").GetString() != Asset || asset.GetProperty("browser_download_url").GetString() != expected) continue;
            var size = asset.GetProperty("size").GetInt64();
            var digest = asset.TryGetProperty("digest", out var property) ? property.GetString() : null;
            if (size is > 0 and <= MaxBytes && digest is { Length: 71 } && digest.StartsWith("sha256:", StringComparison.Ordinal) && digest[7..].All(Uri.IsHexDigit))
                return new(version, new Uri(expected), size, digest[7..],
                    SummarizeNotes(release.TryGetProperty("body", out var body) && body.ValueKind == JsonValueKind.String ? body.GetString() : null));
        }
        throw new InvalidDataException("В выпуске нет проверяемой сборки для Windows x64.");
    }

    internal static string SummarizeNotes(string? body)
    {
        if (string.IsNullOrWhiteSpace(body)) return "Описание изменений не опубликовано.";
        const int maxLength = 600;
        const int maxLines = 4;
        var summary = new List<string>(maxLines);
        var truncated = false;
        var length = 0;
        using var reader = new StringReader(body);
        while (reader.ReadLine() is { } raw)
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#') || line.StartsWith("```", StringComparison.Ordinal)) continue;
            line = Regex.Replace(line, @"\[([^\[\]]+)\]\([^()]*\)", "$1");
            line = line.Replace("**", "").Replace("`", "");
            if (line.StartsWith("- ", StringComparison.Ordinal) || line.StartsWith("* ", StringComparison.Ordinal)) line = "• " + line[2..];
            if (summary.Count == maxLines || length >= maxLength) { truncated = true; break; }
            var available = maxLength - length;
            if (line.Length > available) { summary.Add(line[..available].TrimEnd()); truncated = true; break; }
            summary.Add(line);
            length += line.Length + 1;
        }
        return summary.Count == 0 ? "Описание изменений не опубликовано." : string.Join("\n", summary) + (truncated ? "…" : "");
    }

    internal static async Task<string> DownloadAsync(Release release, string root, IProgress<int> progress)
    {
        var folder = Path.Combine(root, "updates", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, Asset);
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(8));
            using var response = await OpenDownloadAsync(release.Download, timeout.Token);
            response.EnsureSuccessStatusCode();
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using var input = await response.Content.ReadAsStreamAsync(timeout.Token);
            long total = 0;
            await using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, useAsync: true))
            {
                var buffer = new byte[65536];
                int count, percent = -1;
                while ((count = await input.ReadAsync(buffer, timeout.Token)) > 0)
                {
                    total += count;
                    if (total > release.Size) throw new InvalidDataException("Размер обновления не совпадает с указанным на GitHub.");
                    hash.AppendData(buffer, 0, count);
                    await output.WriteAsync(buffer.AsMemory(0, count), timeout.Token);
                    if (percent != total * 100 / release.Size) progress.Report(percent = (int)(total * 100 / release.Size));
                }
            }
            if (total != release.Size || !string.Equals(Convert.ToHexString(hash.GetHashAndReset()), release.Digest, StringComparison.OrdinalIgnoreCase) ||
                ReadVersion(path) != release.Version)
                throw new InvalidDataException("Не удалось подтвердить целостность или версию обновления.");
            return path;
        }
        catch { TryClean(folder); throw; }
    }

    private static async Task<HttpResponseMessage> OpenDownloadAsync(Uri url, CancellationToken token)
    {
        for (var hop = 0; hop < 4; hop++)
        {
            if (url.Scheme != "https" || !url.IsDefaultPort || url.UserInfo.Length != 0 || url.Host is not ("github.com" or "release-assets.githubusercontent.com" or "objects.githubusercontent.com"))
                throw new InvalidDataException("GitHub вернул неожиданный адрес загрузки.");
            var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token);
            if ((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308)) return response;
            using (response) url = new Uri(url, response.Headers.Location ?? throw new InvalidDataException("GitHub не указал адрес загрузки."));
        }
        throw new InvalidDataException("Слишком много перенаправлений при загрузке.");
    }

    internal static void StartInstaller(string downloaded)
    {
        var start = new ProcessStartInfo(downloaded) { UseShellExecute = false };
        start.ArgumentList.Add(ApplyArgument);
        start.ArgumentList.Add(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        start.ArgumentList.Add(Path.GetFileName(Environment.ProcessPath!));
        using var process = Process.Start(start) ?? throw new IOException("Не удалось запустить обновление.");
    }

    internal static void Apply(string[] args)
    {
        var payload = Environment.ProcessPath!;
        var stage = new DirectoryInfo(Path.GetDirectoryName(payload)!);
        if (args.Length != 3 || !int.TryParse(args[1], out var pid) || pid <= 0 ||
            args[2] != Path.GetFileName(args[2]) || args[2].IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            !args[2].EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
            stage.Parent?.Name != "updates" || stage.Parent.Parent?.Name != PortableLibrary.FolderName ||
            !Guid.TryParseExact(stage.Name, "N", out _) || Path.GetFileName(payload) != Asset)
            throw new InvalidDataException("Неверные параметры обновления.");

        var data = stage.Parent.Parent;
        var target = Path.Combine(data.Parent!.FullName, args[2]);
        try
        {
            using var parent = Process.GetProcessById(pid);
            if (!parent.WaitForExit(30000)) throw new IOException("Закройте VibeBooks и повторите обновление.");
        }
        catch (ArgumentException) { } // The original instance has already exited.

        var replacement = Path.Combine(stage.FullName, "replacement.exe");
        var previous = Path.Combine(stage.FullName, "previous.exe");
        using var guard = PortableLibrary.Lock(data.FullName);
        if (ReadVersion(target) >= Current) throw new InvalidDataException("Установленная версия не старее скачанной.");
        File.Copy(payload, replacement);
        File.Replace(replacement, target, previous);
        try { using var restarted = Process.Start(new ProcessStartInfo(target) { UseShellExecute = false, ArgumentList = { "--updated", stage.Name, Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture) } }) ?? throw new IOException("Не удалось перезапустить VibeBooks."); }
        catch { File.Replace(previous, target, null); throw; }
    }

    internal static void Finish(string[] args, string folder)
    {
        if (args.Length != 3 || args[0] != "--updated" || !Guid.TryParseExact(args[1], "N", out _) || !int.TryParse(args[2], out var pid) || pid <= 0) return;
        try
        {
            using var installer = Process.GetProcessById(pid);
            if (!installer.WaitForExit(5000)) return;
        }
        catch (ArgumentException) { }
        TryClean(Path.Combine(folder, "updates", args[1]));
    }

    internal static void TryClean(string folder)
    {
        try { Directory.Delete(folder, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static Version ReadVersion(string path)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("Исполняемый файл VibeBooks не найден.", path);
        var info = FileVersionInfo.GetVersionInfo(path);
        if (info.OriginalFilename is not ("VibeBooks.App.dll" or "VibeBooks.App.exe")) throw new InvalidDataException("Файл не является сборкой VibeBooks.");
        return new(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart);
    }
}
