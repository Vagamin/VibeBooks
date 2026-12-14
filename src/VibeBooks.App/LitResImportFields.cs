using VibeBooks.Core;

namespace VibeBooks.App;

[Flags]
internal enum LitResImportFields
{
    Cover = 1, Description = 2, Isbn = 4, Publisher = 8, Language = 16,
    Year = 32, Pages = 64, Link = 128, Status = 256,
    All = Cover | Description | Isbn | Publisher | Language | Year | Pages | Link | Status
}

internal static class LitResImportFieldSelection
{
    public static LitResBook Apply(this LitResImportFields fields, LitResBook book) => book with
    {
        CoverUrl = fields.HasFlag(LitResImportFields.Cover) ? book.CoverUrl : null,
        CoverPath = fields.HasFlag(LitResImportFields.Cover) ? book.CoverPath : null,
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
