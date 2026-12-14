using System.IO;
using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;
using VibeBooks.Core;

namespace VibeBooks.Metadata;

public static class LocalBookMetadata
{
    private const int CoverLimit = 12 * 1024 * 1024;
    private const int DocumentLimit = 24 * 1024 * 1024;
    public sealed record Draft(Book Book, byte[]? Cover = null);

    public static Draft Read(string path)
    {
        var fallback = new Book { Title = Path.GetFileNameWithoutExtension(path), EditionFormat = "Электронная книга" };
        try
        {
            return Path.GetExtension(path).ToLowerInvariant() switch
            {
                ".fb2" => Fb2(path, fallback),
                ".epub" => Epub(path, fallback),
                ".pdf" => new(fallback),
                _ => new(fallback with { EditionFormat = "Аудиокнига" })
            };
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or XmlException or ArgumentException or NotSupportedException)
        {
            return new(fallback);
        }
    }

    private static Draft Fb2(string path, Book fallback)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length > DocumentLimit) return new(fallback);
        var root = ReadXml(stream).Root;
        var info = Child(Child(root, "description"), "title-info");
        var authors = Children(info, "author").Select(a => string.Join(' ', new[] { "first-name", "middle-name", "last-name" }
            .Select(name => Text(Child(a, name))).Where(v => v.Length != 0))).Where(a => a.Length != 0);
        var coverId = Attribute(Child(Child(info, "coverpage"), "image"), "href");
        byte[]? cover = null;
        if (coverId.StartsWith('#'))
        {
            var binary = Children(root, "binary").FirstOrDefault(e => Attribute(e, "id") == coverId[1..]);
            if (binary?.Value is { Length: > 0 and <= CoverLimit } encoded)
                try { cover = Convert.FromBase64String(encoded); } catch (FormatException) { }
        }
        return Build(fallback, Text(Child(info, "book-title")), authors, Text(Child(info, "lang")), cover);
    }

    private static Draft Epub(string path, Book fallback)
    {
        using var stream = File.OpenRead(path);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        var container = ZipXml(zip.GetEntry("META-INF/container.xml"));
        var packagePath = Attribute(Child(Child(container?.Root, "rootfiles"), "rootfile"), "full-path");
        if (packagePath.Length == 0) return new(fallback);
        var package = ZipXml(zip.GetEntry(packagePath))?.Root;
        var meta = Child(package, "metadata");
        var coverId = Attribute(Children(meta, "meta").FirstOrDefault(e => Attribute(e, "name") == "cover"), "content");
        var manifest = Children(Child(package, "manifest"), "item").ToArray();
        var image = manifest.FirstOrDefault(e => Attribute(e, "properties").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Contains("cover-image"))
            ?? manifest.FirstOrDefault(e => coverId.Length != 0 && Attribute(e, "id") == coverId);
        byte[]? cover = null;
        try
        {
            var href = Attribute(image, "href");
            var archiveBase = new Uri("https://epub.invalid/" + string.Join('/', packagePath.Split('/').Select(Uri.EscapeDataString)));
            if (href.Length != 0 && Uri.TryCreate(archiveBase, href, out var uri) && uri.Scheme == "https" && uri.Host == archiveBase.Host &&
                zip.GetEntry(Uri.UnescapeDataString(uri.AbsolutePath[1..])) is { Length: > 0 and <= CoverLimit } entry)
            {
                using var input = entry.Open();
                var bytes = new byte[(int)entry.Length];
                input.ReadExactly(bytes);
                cover = bytes;
            }
        }
        catch (Exception error) when (error is IOException or InvalidDataException or ArgumentException or UriFormatException) { }
        return Build(fallback, Text(Child(meta, "title")), Children(meta, "creator").Select(Text), Text(Child(meta, "language")), cover);
    }

    private static Draft Build(Book fallback, string title, IEnumerable<string> authors, string language, byte[]? cover) => new(
        fallback with { Title = title.Length == 0 ? fallback.Title : title, Authors = string.Join(", ", authors.Where(a => a.Length != 0)), Language = language }, cover);

    private static XDocument? ZipXml(ZipArchiveEntry? entry)
    {
        if (entry is null || entry.Length > DocumentLimit) return null;
        using var input = entry.Open();
        return ReadXml(input);
    }

    private static XDocument ReadXml(Stream stream)
    {
        using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = DocumentLimit });
        return XDocument.Load(reader);
    }

    private static IEnumerable<XElement> Children(XElement? node, string name) => node?.Elements().Where(e => e.Name.LocalName == name) ?? [];
    private static XElement? Child(XElement? node, string name) => Children(node, name).FirstOrDefault();
    private static string Text(XElement? node) => node?.Value.Trim() ?? "";
    private static string Attribute(XElement? node, string name) => node?.Attributes().FirstOrDefault(a => a.Name.LocalName == name)?.Value ?? "";
}
