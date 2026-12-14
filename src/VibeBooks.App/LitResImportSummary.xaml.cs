using System.Windows;
using System.Windows.Controls;
using VibeBooks.Core;

namespace VibeBooks.App;

internal partial class LitResImportSummary : UserControl
{
    public LitResImportSummary() => InitializeComponent();

    public void ShowResult(LitResImportResult result)
    {
        Caption.Text = result.CatalogChanged ? "Изменения сохранены в каталоге VibeBooks." : "Каталог не изменился.";
        Added.Text = result.Added.ToString();
        Linked.Text = result.Linked.ToString();
        Unchanged.Text = result.Unchanged.ToString();
        CoversSaved.Text = result.SavedCovers.Count.ToString();
        var notes = new List<string>();
        if (result.UpdatedCoversOnly > 0) notes.Add($"Добавлена обложка к существующим карточкам: {result.UpdatedCoversOnly}.");
        if (result.UpdatedLinks > 0) notes.Add($"Ссылки обновлены у существующих карточек: {result.UpdatedLinks}.");
        if (result.UpdatedMetadata > 0) notes.Add($"Заполнены сведения в существующих карточках: {result.UpdatedMetadata}.");
        if (result.UpdatedStatuses > 0) notes.Add($"Обновлены статусы чтения: {result.UpdatedStatuses}.");
        if (result.Ambiguous > 0) notes.Add($"Пропущено из-за неоднозначного совпадения: {result.Ambiguous}.");
        if (result.CoverFailures > 0) notes.Add($"Не удалось загрузить обложки: {result.CoverFailures}.");
        Details.Text = string.Join(" ", notes);
        Details.Visibility = notes.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        Visibility = Visibility.Visible;
    }
}
