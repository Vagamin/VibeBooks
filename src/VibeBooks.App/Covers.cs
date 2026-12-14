using System.IO;
using System.Windows.Media.Imaging;

namespace VibeBooks.App;

internal static class Covers
{
    private const long MaxBytes = 20 * 1024 * 1024;
    private static readonly string Folder = Path.Combine(PortableLibrary.Folder, "covers");

    public static BitmapImage Load(string path, int width = 600)
    {
        using var file = File.OpenRead(path);
        return Load(file, width);
    }

    private static BitmapImage Load(Stream file, int width)
    {
        if (file.Length > MaxBytes) throw new InvalidDataException("Обложка должна занимать не более 20 МБ.");
        var decoder = BitmapDecoder.Create(file, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
        if (decoder.Frames.Count == 0 || decoder is not (JpegBitmapDecoder or PngBitmapDecoder))
            throw new InvalidDataException("Выберите изображение JPG или PNG.");
        var frame = decoder.Frames[0];
        if (frame.PixelWidth > 12000 || frame.PixelHeight > 12000 || (long)frame.PixelWidth * frame.PixelHeight > 40_000_000)
            throw new InvalidDataException("Выберите изображение не больше 40 мегапикселей (до 12 000 пикселей по каждой стороне).");
        file.Position = 0;
        var image = new BitmapImage();
        image.BeginInit();
        image.StreamSource = file;
        image.CacheOption = BitmapCacheOption.OnLoad;
        // Never enlarge small originals or allocate an unbounded bitmap for a tall scan.
        var maxHeight = width * 3;
        if ((long)frame.PixelHeight * Math.Min(width, frame.PixelWidth) > (long)maxHeight * frame.PixelWidth)
            image.DecodePixelHeight = maxHeight;
        else image.DecodePixelWidth = Math.Min(width, frame.PixelWidth);
        image.EndInit();
        image.Freeze();
        return image;
    }

    public static string Store(string source) => Store(Load(source));

    public static string Store(byte[] source)
        => Store(Load(source));

    public static BitmapImage Load(byte[] source)
    {
        using var stream = new MemoryStream(source, writable: false);
        return Load(stream, 600);
    }

    private static string Store(BitmapImage bitmap)
    {
        Directory.CreateDirectory(Folder);
        var path = Path.Combine(Folder, $"{Guid.NewGuid():N}.jpg");
        try
        {
            using var target = File.Create(path);
            var encoder = new JpegBitmapEncoder { QualityLevel = 88 };
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            encoder.Save(target);
        }
        catch { Remove(path); throw; }
        return path;
    }

    public static void Remove(string? path)
    {
        if (path is null || !string.Equals(Path.GetDirectoryName(path), Folder, StringComparison.OrdinalIgnoreCase)
            || Path.GetExtension(path) != ".jpg" || !Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out _)) return;
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
