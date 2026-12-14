using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using VibeBooks.Core;
using VibeBooks.Metadata;

namespace VibeBooks.App;

internal partial class LitResLinksWindow : Window
{
    private readonly ICatalog catalog;
    private readonly string dataFolder;
    private readonly LitResLinkLookup lookup;
    private readonly CancellationTokenSource lifetime = new();
    private bool checking, reviewing, saving, completed, closed;
    private LitResImportFields fields = LitResImportFields.All;

    public bool CatalogChanged { get; private set; }

    public LitResLinksWindow(ICatalog catalog, string dataFolder, LitResLinkLookup? lookup = null)
    {
        this.catalog = catalog;
        this.dataFolder = dataFolder;
        this.lookup = lookup ?? new();
        InitializeComponent();
        SourceInitialized += (_, _) => MainWindow.ApplyDarkTitleBar(this);
        Loaded += (_, _) => Links.Focus();
        Closing += (_, args) => args.Cancel = saving;
        Closed += (_, _) => { closed = true; lifetime.Cancel(); lifetime.Dispose(); };
        ShowPreview(false);
    }

    private void ShowPreview(bool show)
    {
        reviewing = show;
        Summary.Visibility = Visibility.Collapsed;
        Toolbar.Visibility = Visibility.Visible;
        PreviewActions.Visibility = PreviewPanel.Visibility = BackButton.Visibility = ImportButton.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        LinkActions.Visibility = Links.Visibility = CheckButton.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        Instructions.Text = show
            ? "Отметьте книги и при необходимости настройте поля импорта. Ваши заметки, оценки и вложения сохранятся."
            : $"Откройте покупки в своём браузере и вставьте ссылки на книги — по одной на строку, до {LitResLinkLookup.MaxLinks} за раз. Входить в Литрес в VibeBooks не нужно.";
        UpdateActions();
    }

    private void UpdateActions()
    {
        if (closed || Preview is null) return;
        CheckButton.IsEnabled = !checking && !string.IsNullOrWhiteSpace(Links.Text);
        Links.IsReadOnly = checking;
        LinkActions.IsEnabled = !checking;
        CloseButton.IsEnabled = !saving;
        Preview.IsHitTestVisible = !saving;
        PreviewActions.IsEnabled = !saving && !completed;
        BackButton.IsEnabled = !saving;
        ImportButton.IsEnabled = reviewing && !saving && !completed && Preview.SelectedItems.Count > 0;
        SelectionText.Text = $"Выбрано: {Preview.SelectedItems.Count} из {Preview.Items.Count}";
    }

    private void LinksChanged(object sender, TextChangedEventArgs e) { StatusText.Text = ""; UpdateActions(); }
    private void SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateActions();
    private void SelectAllClick(object sender, RoutedEventArgs e) => Preview.SelectAll();
    private void ClearSelectionClick(object sender, RoutedEventArgs e) => Preview.UnselectAll();
    private void FieldsClick(object sender, RoutedEventArgs e)
    {
        var dialog = new LitResFieldsWindow(fields, hasStatuses: false) { Owner = this };
        if (dialog.ShowDialog() == true) fields = dialog.Fields;
    }
    private void CloseClick(object sender, RoutedEventArgs e) => Close();
    private void BackClick(object sender, RoutedEventArgs e) { StatusText.Text = ""; ShowPreview(false); Links.Focus(); }

    private void OpenPurchasesClick(object sender, RoutedEventArgs e)
    {
        try { using var process = Process.Start(new ProcessStartInfo(LitResPage.PurchasesUrl) { UseShellExecute = true }); }
        catch (Exception) { StatusText.Text = "Не удалось открыть браузер. Откройте «Купленное» на litres.ru вручную."; }
    }

    private void BulkClick(object sender, RoutedEventArgs e)
    {
        var bulk = new LitResImportWindow(catalog, dataFolder) { Owner = this };
        bulk.ShowDialog();
        CatalogChanged |= bulk.CatalogChanged;
        if (bulk.CatalogChanged) StatusText.Text = "Массовый импорт завершён. Можно добавить другие книги по ссылкам.";
    }

    private async void CheckClick(object sender, RoutedEventArgs e)
    {
        if (!CheckButton.IsEnabled) return;
        checking = true;
        UpdateActions();
        StatusText.Text = "Загружаем открытые карточки Литрес…";
        try
        {
            var result = await lookup.ReadAsync(Links.Text, lifetime.Token);
            if (closed) return;
            var messages = new List<string>();
            if (result.InvalidLines.Count > 0) messages.Add($"Не ссылки на книги Литрес (строки {LineNumbers(result.InvalidLines)}).");
            if (result.FailedLines.Count > 0) messages.Add($"Карточки не загрузились (строки {LineNumbers(result.FailedLines)}).");
            if (result.Books.Count == 0) messages.Insert(0, "Нет карточек для импорта.");
            else
            {
                completed = false;
                Preview.ItemsSource = result.Books;
                Preview.SelectAll();
                ShowPreview(true);
                Preview.Focus();
            }
            StatusText.Text = string.Join(" ", messages);
        }
        catch (OperationCanceledException) when (closed) { }
        catch (ArgumentException error) { if (!closed) StatusText.Text = error.Message; }
        catch (Exception) { if (!closed) StatusText.Text = "Не удалось проверить ссылки. Попробуйте ещё раз."; }
        finally { checking = false; UpdateActions(); }
    }

    private static string LineNumbers(IReadOnlyList<int> lines) => string.Join(", ", lines.Take(8))
        + (lines.Count > 8 ? $" и ещё {lines.Count - 8}" : "");

    private async void ImportClick(object sender, RoutedEventArgs e)
    {
        if (!ImportButton.IsEnabled) return;
        var selection = Preview.SelectedItems.Cast<LitResBook>().ToArray();
        saving = true;
        UpdateActions();
        StatusText.Text = "Сохраняем карточки…";
        try
        {
            var result = await LitResImportService.ImportAsync(catalog, selection, new Progress<int>(count =>
            {
                if (saving && !completed) StatusText.Text = $"Подготовлено карточек: {count} из {selection.Length}…";
            }), fields: fields);
            completed = true;
            CatalogChanged |= result.CatalogChanged;
            StatusText.Text = "";
            Instructions.Text = "Результат импорта по ссылкам";
            Toolbar.Visibility = PreviewPanel.Visibility = ImportButton.Visibility = Visibility.Collapsed;
            Summary.ShowResult(result);
            CloseButton.Focus();
        }
        catch (Exception) { StatusText.Text = "Не удалось сохранить карточки. Каталог не изменён; можно повторить импорт."; }
        finally { saving = false; UpdateActions(); }
    }
}
