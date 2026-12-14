using System.IO;

namespace VibeBooks.App;

internal static class AttachmentFormats
{
    private const string Books = "*.fb2;*.epub;*.pdf";
    private const string Audio = "*.mp3;*.m4b;*.m4a;*.aac;*.flac;*.ogg;*.opus;*.wav;*.wma";

    public const string Filter = "Книги и аудио|" + Books + ";" + Audio + "|Электронные книги|" + Books + "|Аудиофайлы|" + Audio;
    public static bool IsSupported(string path) => Path.GetExtension(path).ToLowerInvariant() is
        ".fb2" or ".epub" or ".pdf" or ".mp3" or ".m4b" or ".m4a" or ".aac" or ".flac" or ".ogg" or ".opus" or ".wav" or ".wma";
}
