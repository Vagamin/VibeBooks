using System.Windows;
using System.Windows.Controls;

namespace VibeBooks.App;

internal partial class LitResFieldsWindow : Window
{
    private static readonly (LitResImportFields Field, string Label)[] Options =
    [
        (LitResImportFields.Cover, "Обложка"), (LitResImportFields.Description, "Аннотация"),
        (LitResImportFields.Isbn, "ISBN"), (LitResImportFields.Publisher, "Издательство"),
        (LitResImportFields.Language, "Язык"), (LitResImportFields.Year, "Год издания"),
        (LitResImportFields.Pages, "Число страниц"), (LitResImportFields.Link, "Ссылка на Литрес"),
        (LitResImportFields.Genres, "Жанры"), (LitResImportFields.Series, "Серия"),
        (LitResImportFields.Translators, "Переводчики"),
        (LitResImportFields.Tags, "Теги"),
        (LitResImportFields.AgeRating, "Возраст"),
        (LitResImportFields.SeriesNumber, "Номер в серии"),
        (LitResImportFields.WrittenDate, "Дата написания"),
        (LitResImportFields.Status, "Статус чтения")
    ];

    public LitResImportFields Fields { get; private set; }

    public LitResFieldsWindow(LitResImportFields fields, bool hasStatuses)
    {
        Fields = fields;
        InitializeComponent();
        SourceInitialized += (_, _) => MainWindow.ApplyDarkTitleBar(this);
        foreach (var (field, label) in Options)
        {
            if (field == LitResImportFields.Status && !hasStatuses) continue;
            FieldRows.Children.Add(new CheckBox { Content = label, Tag = field, IsChecked = fields.HasFlag(field), Style = (Style)FindResource("OptionSwitch") });
        }
    }

    private void ApplyClick(object sender, RoutedEventArgs e)
    {
        foreach (var option in FieldRows.Children.OfType<CheckBox>())
        {
            var field = (LitResImportFields)option.Tag;
            Fields = option.IsChecked == true ? Fields | field : Fields & ~field;
        }
        DialogResult = true;
    }
}
