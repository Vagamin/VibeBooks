using VibeBooks.Core;

namespace VibeBooks.App;

[Flags]
internal enum LitResImportFields
{
    Cover = 1, Description = 2, Isbn = 4, Publisher = 8, Language = 16,
    Year = 32, Pages = 64, Link = 128, Status = 256,
    Genres = 512, Series = 1024, Translators = 2048,
    Tags = 4096, AgeRating = 8192, SeriesNumber = 16384, WrittenDate = 32768,
    All = Tags | AgeRating | SeriesNumber | WrittenDate | Genres | Series | Translators | Cover | Description | Isbn | Publisher | Language | Year | Pages | Link | Status
}

internal static class LitResImportFieldSelection
{
    public static LitResBook Apply(this LitResImportFields fields, LitResBook book) => book with
    {
        CoverUrl = fields.HasFlag(LitResImportFields.Cover) ? book.CoverUrl : null,
        CoverPath = fields.HasFlag(LitResImportFields.Cover) ? book.CoverPath : null,
        Tags = fields.HasFlag(LitResImportFields.Tags) ? book.Tags : "",
        AgeRating = fields.HasFlag(LitResImportFields.AgeRating) ? book.AgeRating : "",
        SeriesNumber = fields.HasFlag(LitResImportFields.SeriesNumber) ? book.SeriesNumber : "",
        WrittenDate = fields.HasFlag(LitResImportFields.WrittenDate) ? book.WrittenDate : "",
        Genres = fields.HasFlag(LitResImportFields.Genres) ? book.Genres : "",
        Series = fields.HasFlag(LitResImportFields.Series) ? book.Series : "",
        Translators = fields.HasFlag(LitResImportFields.Translators) ? book.Translators : "",
        Description = fields.HasFlag(LitResImportFields.Description) ? book.Description : "",
        Isbn = fields.HasFlag(LitResImportFields.Isbn) ? book.Isbn : "",
        Publisher = fields.HasFlag(LitResImportFields.Publisher) ? book.Publisher : "",
        Language = fields.HasFlag(LitResImportFields.Language) ? book.Language : "",
        Year = fields.HasFlag(LitResImportFields.Year) ? book.Year : null,
        Pages = fields.HasFlag(LitResImportFields.Pages) ? book.Pages : null,
        PageUrl = fields.HasFlag(LitResImportFields.Link) ? book.PageUrl : null,
        Status = fields.HasFlag(LitResImportFields.Status) ? book.Status : null,
        UpdateExistingStatus = fields.HasFlag(LitResImportFields.Status) && book.UpdateExistingStatus
    };
}
