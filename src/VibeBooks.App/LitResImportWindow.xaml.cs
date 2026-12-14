using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using VibeBooks.Core;
using VibeBooks.Metadata;

namespace VibeBooks.App;

public partial class LitResImportWindow : Window
{
    private readonly ICatalog catalog;
    private readonly string browserFolder;
    private readonly Dictionary<string, LitResBook> collected = [];
    private const string BrowseInstructions = "Выберите полку, пролистайте её, чтобы загрузить книги, и нажмите «Собрать карточки». Кнопка «Проверить список» покажет книги со всех собранных полок.";
    private static readonly (string Label, string Url, string Hint)[] Shelves =
        [("Купленное", LitResPage.PurchasesUrl, "Ваши покупки. Эта полка не сообщает статус чтения."),
         ("Читаю и слушаю", LitResPage.ReadingUrl, "Начатые книги и аудиокниги. Импортируются со статусом «Читаю»."),
         ("Прочитано", LitResPage.FinishedUrl, "Завершённые или отмеченные прочитанными книги. Импортируются со статусом «Прочитано».")];
    private bool closed, navigating, reading, reviewing, saving, completed, forgetting;
    private LitResImportFields fields = LitResImportFields.All;

    public bool CatalogChanged { get; private set; }

    public LitResImportWindow(ICatalog catalog, string dataFolder)
    {
        this.catalog = catalog;
        browserFolder = Path.Combine(dataFolder, "LitResWebView");
        InitializeComponent();
        ShelfPicker.ItemsSource = Shelves.Select(shelf => shelf.Label).ToArray();
        ShelfPicker.SelectedIndex = 0;
        Instructions.Text = BrowseInstructions;
        SourceInitialized += (_, _) => MainWindow.ApplyDarkTitleBar(this);
        Loaded += LoadBrowser;
        Closing += (_, args) => args.Cancel = saving || forgetting;
        Closed += (_, _) => { closed = true; Browser.Dispose(); };
    }

    private async void LoadBrowser(object sender, RoutedEventArgs e)
    {
        Loaded -= LoadBrowser;
        try
        {
            var environment = await CoreWebView2Environment.CreateAsync(userDataFolder: browserFolder);
            if (closed) return;
            var options = environment.CreateCoreWebView2ControllerOptions();
            options.IsInPrivateModeEnabled = false;
            await Browser.EnsureCoreWebView2Async(environment, options);
            if (closed) return;
            var core = Browser.CoreWebView2;
            core.Profile.PreferredColorScheme = Background is SolidColorBrush brush && brush.Color.R < 100
                ? CoreWebView2PreferredColorScheme.Dark : CoreWebView2PreferredColorScheme.Light;
            core.Settings.IsPasswordAutosaveEnabled = false;
            core.Settings.IsGeneralAutofillEnabled = false;
            core.Settings.IsWebMessageEnabled = false;
            core.Settings.AreHostObjectsAllowed = false;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.AreBrowserAcceleratorKeysEnabled = false;
            core.DownloadStarting += (_, download) => { download.Cancel = true; download.Handled = true; };
            core.PermissionRequested += (_, permission) => permission.State = CoreWebView2PermissionState.Deny;
            core.NewWindowRequested += (_, popup) =>
            {
                popup.Handled = true;
                StatusText.Text = "Всплывающие окна отключены. Если требуется вход, воспользуйтесь формой на сайте Литрес.";
            };
            core.NavigationStarting += (_, navigation) =>
            {
                if (forgetting && navigation.Uri == "about:blank") return;
                if (!Uri.TryCreate(navigation.Uri, UriKind.Absolute, out var url) || !LitResPage.IsLitRes(url))
                {
                    navigation.Cancel = true;
                    StatusText.Text = "Переход за пределы litres.ru заблокирован. Используйте способ входа на самом сайте Литрес.";
                    return;
                }
                navigating = true;
                UpdateActions();
            };
            core.SourceChanged += (_, _) => UpdateActions();
            core.NavigationCompleted += (_, navigation) =>
            {
                navigating = false;
                UpdateActions();
                if (reviewing || forgetting) return;
                if (navigation.IsSuccess) StatusText.Text = "Если Литрес попросит, войдите в аккаунт. Затем соберите карточки с нужной полки.";
                else if (navigation.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled)
                    StatusText.Text = "Не удалось открыть сайт Литрес. Проверьте подключение и повторите попытку.";
            };
            core.Navigate(LitResPage.PurchasesUrl);
            UpdateActions();
        }
        catch (WebView2RuntimeNotFoundException)
        {
            if (!closed) StatusText.Text = "Для импорта установите Microsoft Edge WebView2 Runtime и снова откройте это окно.";
        }
        catch (Exception)
        {
            if (!closed) StatusText.Text = "Не удалось запустить встроенный браузер. Проверьте установку Microsoft Edge WebView2 Runtime.";
        }
    }

    private void UpdateActions()
    {
        if (closed) return;
        ShelfPicker.IsEnabled = !forgetting && !reading && Browser.CoreWebView2 is not null;
        PurchasesButton.IsEnabled = !forgetting && !saving && !completed;
        CollectButton.IsEnabled = !forgetting && !reviewing && !navigating && !reading && LitResPage.IsCollectable(Browser.Source);
        UpdateStatuses.IsEnabled = !saving && !forgetting && fields.HasFlag(LitResImportFields.Status) && collected.Values.Any(book => book.Status.HasValue);
        FieldsButton.IsEnabled = !saving && !forgetting && !completed;
        ReviewButton.IsEnabled = !forgetting && !reviewing && !reading && collected.Count > 0;
        ReviewButton.Content = $"Проверить список ({collected.Count})";
        CloseButton.IsEnabled = !saving && !forgetting;
        ForgetSessionButton.IsEnabled = !saving && !reading && !forgetting && Browser.CoreWebView2 is not null;
        SelectAllButton.IsEnabled = DeselectButton.IsEnabled = !saving && !completed;
        PreviewList.IsHitTestVisible = !saving;
        SaveButton.IsEnabled = reviewing && !saving && !forgetting && !completed && PreviewList.SelectedItems.Count > 0;
    }

    private async void ForgetSessionClick(object sender, RoutedEventArgs e)
    {
        if (!ForgetSessionButton.IsEnabled || Browser.CoreWebView2 is not { } core) return;
        if (!LibraryDialog.Confirm(this, "Забыть вход в Литрес?",
            "Сохранённый вход будет удалён из VibeBooks. Каталог и сессия в обычном браузере не изменятся. Несохранённый список для импорта будет сброшен.", "Забыть вход")) return;

        forgetting = true;
        UpdateActions();
        Browser.IsEnabled = false;
        StatusText.Text = "Удаляем сохранённый вход…";
        var cleared = false;
        try
        {
            // Unload the current page before clearing its data so it cannot recreate local session state.
            var unloaded = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnNavigationCompleted(object? _, CoreWebView2NavigationCompletedEventArgs args)
            {
                if (core.Source == "about:blank" && args.IsSuccess) unloaded.TrySetResult(true);
            }
            core.NavigationCompleted += OnNavigationCompleted;
            try
            {
                core.Navigate("about:blank");
                await unloaded.Task.WaitAsync(TimeSpan.FromSeconds(10));
            }
            finally { core.NavigationCompleted -= OnNavigationCompleted; }
            await core.Profile.ClearBrowsingDataAsync();
            collected.Clear();
            PreviewList.ItemsSource = null;
            cleared = true;
        }
        catch (Exception) { StatusText.Text = "Не удалось удалить сохранённый вход. Попробуйте ещё раз."; }
        finally
        {
            forgetting = false;
            Browser.IsEnabled = true;
            UpdateActions();
        }
        if (cleared) Close();
    }

    private void PurchasesClick(object sender, RoutedEventArgs e)
    {
        if (reviewing) { ShowReview(false); StatusText.Text = $"Собрано карточек: {collected.Count}."; }
    }

    private void ShelfChanged(object sender, SelectionChangedEventArgs e)
    {
        int index = ShelfPicker.SelectedIndex;
        if (index < 0 || index >= Shelves.Length) return;
        var shelf = Shelves[index];
        ShelfHint.Text = shelf.Hint;
        Browser?.CoreWebView2?.Navigate(shelf.Url);
    }

    private async void CollectClick(object sender, RoutedEventArgs e)
    {
        if (!CollectButton.IsEnabled || Browser.CoreWebView2 is not { } core) return;
        var shelf = Browser.Source;
        reading = true;
        UpdateActions();
        try
        {
            var result = await core.ExecuteScriptWithResultAsync(LitResPage.ReadCardsScript);
            if (closed) return;
            if (!result.Succeeded || navigating || !Equals(shelf, Browser.Source))
            {
                StatusText.Text = "Не удалось прочитать список. Откройте нужную полку и попробуйте ещё раз.";
                return;
            }
            var cards = LitResPage.ParseCards(result.ResultAsJson, shelf);
            foreach (var card in cards)
                collected[card.Id] = collected.TryGetValue(card.Id, out var previous) ? LitResPage.MergeCard(previous, card) : card;
            StatusText.Text = cards.Count == 0
                ? "На этой полке не найдено карточек. Проверьте вход и дождитесь загрузки списка."
                : $"На странице найдено: {cards.Count}. Всего собрано: {collected.Count}.";
        }
        catch (Exception)
        {
            if (!closed) StatusText.Text = "Не удалось разобрать страницу. Дождитесь загрузки списка и повторите попытку.";
        }
        finally { reading = false; UpdateActions(); }
    }

    private void ReviewClick(object sender, RoutedEventArgs e)
    {
        PreviewList.ItemsSource = collected.Values.OrderBy(b => b.Title, StringComparer.CurrentCultureIgnoreCase).ToArray();
        PreviewList.SelectAll();
        ShowReview(true);
        SelectionChanged(null, null);
    }

    private void ShowReview(bool show)
    {
        reviewing = show;
        Browser.Visibility = CollectButton.Visibility = ReviewButton.Visibility = ShelfControls.Visibility = ShelfHint.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        PreviewList.Visibility = SelectAllButton.Visibility = DeselectButton.Visibility = FieldsButton.Visibility = SaveButton.Visibility = PurchasesButton.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        UpdateStatusOptions();
        Instructions.Text = show
            ? "Отметьте книги и при необходимости настройте поля импорта. Ваши заметки, оценки и вложения сохранятся."
            : BrowseInstructions;
        UpdateActions();
    }

    private void SelectionChanged(object? sender, SelectionChangedEventArgs? e)
    {
        if (!reviewing || saving || completed) return;
        StatusText.Text = $"Выбрано карточек: {PreviewList.SelectedItems.Count} из {collected.Count}.";
        UpdateActions();
    }

    private void SelectAllClick(object sender, RoutedEventArgs e) => PreviewList.SelectAll();
    private void DeselectClick(object sender, RoutedEventArgs e) => PreviewList.UnselectAll();
    private void UpdateStatusOptions() => StatusOptions.Visibility = reviewing && fields.HasFlag(LitResImportFields.Status)
        && collected.Values.Any(book => book.Status.HasValue) ? Visibility.Visible : Visibility.Collapsed;

    private void FieldsClick(object sender, RoutedEventArgs e)
    {
        var dialog = new LitResFieldsWindow(fields, collected.Values.Any(book => book.Status.HasValue)) { Owner = this };
        if (dialog.ShowDialog() != true) return;
        fields = dialog.Fields;
        if (!fields.HasFlag(LitResImportFields.Status)) UpdateStatuses.IsChecked = false;
        UpdateStatusOptions();
        UpdateActions();
    }
    private void CloseClick(object sender, RoutedEventArgs e) => Close();

    private async void SaveClick(object sender, RoutedEventArgs e)
    {
        if (!SaveButton.IsEnabled) return;
        var selection = PreviewList.SelectedItems.Cast<LitResBook>().ToArray();
        saving = true;
        UpdateActions();
        StatusText.Text = "Сохраняем карточки…";
        try
        {
            var result = await LitResImportService.ImportAsync(catalog, selection, new Progress<int>(count =>
            {
                if (saving && !completed) StatusText.Text = $"Подготовлено карточек: {count} из {selection.Length}…";
            }), fetchDetails: true, updateExistingStatuses: UpdateStatuses.IsChecked == true, fields: fields);
            completed = true;
            CatalogChanged = result.CatalogChanged;
            StatusText.Text = "";
            Instructions.Text = "Результат массового импорта";
            Toolbar.Visibility = ContentPanel.Visibility = SaveButton.Visibility = StatusOptions.Visibility = Visibility.Collapsed;
            Summary.ShowResult(result);
            CloseButton.Focus();
        }
        catch (Exception)
        {
            StatusText.Text = "Не удалось сохранить карточки. Каталог не изменён; можно повторить импорт.";
        }
        finally { saving = false; UpdateActions(); }
    }
}
