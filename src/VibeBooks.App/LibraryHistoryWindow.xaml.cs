using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using VibeBooks.Core;

namespace VibeBooks.App;

internal partial class LibraryHistoryWindow : Window
{
    private const int PageSize = 60;
    private readonly ICatalog catalog;
    private readonly ObservableCollection<HistoryRow> rows = [];
    private int request;
    private bool closed;
    private DateTime month = new(DateTime.Today.Year, DateTime.Today.Month, 1);
    private HistoryMetric? metric;
    private Guid? batch;
    private int monthRequest;
    private static readonly CultureInfo Russian = CultureInfo.GetCultureInfo("ru-RU");
    private const string CheckIcon = "M2,8 L6,12 14,4";
    private const string BookIcon = "M4,2 H13 V14 H4 Q2,14 2,12 V4 Q2,2 4,2 M2,11 Q2,9 4,9 H13";
    private const string FileIcon = "M4,2 H9 L13,6 V14 H4 Z M9,2 V6 H13 M6,9 H11 M6,11 H11";
    private string MonthLabel => Russian.TextInfo.ToTitleCase(month.ToString("MMMM yyyy", Russian));
    public Guid? SelectedBook { get; private set; }

    public LibraryHistoryWindow(ICatalog catalog)
    {
        this.catalog = catalog;
        InitializeComponent();
        Events.ItemsSource = rows;
        SourceInitialized += (_, _) => MainWindow.ApplyDarkTitleBar(this);
        Closed += (_, _) => closed = true;
        KindPicker.ItemsSource = new[] { new KindChoice(null, "Все события"), new KindChoice(ActivityKind.Added, "Добавление книг"),
            new KindChoice(ActivityKind.Imported, "Импорт книг"), new KindChoice(ActivityKind.StatusChanged, "Статусы чтения"),
            new KindChoice(ActivityKind.AttachmentAdded, "Добавление вложений"), new KindChoice(ActivityKind.AttachmentRemoved, "Удаление вложений"),
            new KindChoice(ActivityKind.AttachmentRelinked, "Исправление путей"),
            new KindChoice(ActivityKind.Edited, "Изменения карточек"), new KindChoice(ActivityKind.Deleted, "Удаление книг"),
            new KindChoice(ActivityKind.Restored, "Восстановление каталога") };
        KindPicker.SelectedIndex = 0;
        Loaded += async (_, _) => await LoadMonthAsync();
    }

    private async void FilterChanged(object sender, SelectionChangedEventArgs e)
    {
        metric = null;
        batch = null;
        await LoadAsync(reset: true);
    }
    private async void MoreClick(object sender, RoutedEventArgs e) => await LoadAsync(reset: false);

    private (DateTimeOffset From, DateTimeOffset Until) MonthRange() => (new(month), new(month.AddMonths(1)));

    private async Task LoadMonthAsync()
    {
        var version = ++monthRequest;
        var range = MonthRange();
        MonthTitle.Text = MonthLabel;
        MonthTitle.ToolTip = null;
        NextMonthButton.IsEnabled = month.AddMonths(1) <= DateTime.Today;
        void SetMetrics(HistorySummary? summary)
        {
            SetMetric(FinishedMetric, "Прочитано", "Отмечено прочитанными", summary?.Finished, CheckIcon);
            SetMetric(AddedMetric, "Новые книги", "Добавлено книг", summary?.Added, BookIcon);
            SetMetric(FilesMetric, "Вложения", "Добавлено вложений", summary?.Attachments, FileIcon);
        }
        SetMetrics(null);
        try
        {
            var summary = await Task.Run(() => catalog.GetHistorySummary(range.From, range.Until));
            if (!closed && version == monthRequest) SetMetrics(summary);
        }
        catch (Exception) { if (!closed && version == monthRequest) MonthTitle.ToolTip = "Не удалось загрузить сводку"; }
    }

    private static void SetMetric(Button button, string label, string description, int? total, string icon)
    {
        var count = total?.ToString("N0", Russian) ?? "—";
        button.Content = new MetricFace(count, label, icon);
        AutomationProperties.SetName(button, $"{description}: {count}");
        button.ToolTip = $"{description}: {count} · Показать события месяца";
    }

    private async Task ChangeMonth(int shift)
    {
        if (shift < 0 && month.Year == 1 && month.Month == 1) return;
        month = month.AddMonths(shift);
        await Task.WhenAll(LoadMonthAsync(), metric is null ? Task.CompletedTask : LoadAsync(reset: true));
    }

    private async void PreviousMonth(object sender, RoutedEventArgs e) => await ChangeMonth(-1);
    private async void NextMonth(object sender, RoutedEventArgs e) => await ChangeMonth(1);

    private async void MetricClick(object sender, RoutedEventArgs e)
    {
        var selected = sender == FinishedMetric ? HistoryMetric.Finished : sender == AddedMetric ? HistoryMetric.Added : HistoryMetric.Attachments;
        metric = metric == selected ? null : selected;
        batch = null;
        await LoadAsync(reset: true);
    }

    private async void BatchClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: HistoryRow { Event.BatchId: { } id } }) return;
        batch = id;
        metric = null;
        await LoadAsync(reset: true);
    }

    private async void BackClick(object sender, RoutedEventArgs e)
    {
        batch = null;
        metric = null;
        await LoadAsync(reset: true);
    }

    private async Task LoadAsync(bool reset)
    {
        var version = ++request;
        var scoped = metric.HasValue || batch.HasValue;
        var filter = scoped ? null : (KindPicker.SelectedItem as KindChoice)?.Kind;
        FinishedMetric.Tag = metric == HistoryMetric.Finished ? "Active" : null;
        AddedMetric.Tag = metric == HistoryMetric.Added ? "Active" : null;
        FilesMetric.Tag = metric == HistoryMetric.Attachments ? "Active" : null;
        KindPicker.Visibility = scoped ? Visibility.Collapsed : Visibility.Visible;
        BackToHistory.Visibility = scoped ? Visibility.Visible : Visibility.Collapsed;
        Scope.Visibility = scoped ? Visibility.Visible : Visibility.Collapsed;
        Scope.Text = batch.HasValue ? "События этого импорта" : $"{MonthLabel} · {metric switch
        {
            HistoryMetric.Finished => "отмечено прочитанными", HistoryMetric.Added => "добавленные книги", _ => "добавленные вложения"
        }}";
        if (reset) rows.Clear();
        var before = rows.Count == 0 ? long.MaxValue : rows[^1].Event.Id;
        More.IsEnabled = false;
        if (rows.Count == 0) SetHint("Загружаем историю…", "");
        try
        {
            var range = MonthRange();
            var query = new HistoryQuery(filter, before, PageSize + 1, metric.HasValue ? range.From : null, metric.HasValue ? range.Until : null, metric, batch);
            var page = await Task.Run(() => catalog.GetHistory(query));
            if (closed || version != request) return;
            foreach (var item in page.Take(PageSize))
                rows.Add(new HistoryRow(item, rows.Count == 0 || rows[^1].Event.At.LocalDateTime.Date != item.At.LocalDateTime.Date));
            More.Visibility = page.Count > PageSize ? Visibility.Visible : Visibility.Collapsed;
            if (rows.Count > 0) EmptyState.Visibility = Visibility.Collapsed;
            else if (filter is null && !scoped) SetHint("История пока пуста", "Здесь появятся новые действия с книгами.");
            else SetHint("Нет событий", metric.HasValue ? "Попробуйте выбрать другой месяц или открыть всю ленту." : "Для этого фильтра пока нет записей.");
        }
        catch (Exception)
        {
            if (closed || version != request) return;
            More.Visibility = Visibility.Visible;
            SetHint("Не удалось загрузить историю", "Нажмите «Повторить», чтобы попробовать ещё раз.");
            More.Content = "Повторить";
            return;
        }
        finally { if (!closed && version == request) More.IsEnabled = true; }
        More.Content = "Показать ещё";
    }

    private void SetHint(string title, string detail)
    {
        HintTitle.Text = title;
        Hint.Text = detail;
        EmptyState.Visibility = Visibility.Visible;
    }

    private void OpenClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: HistoryRow row }) OpenCard(row);
    }

    private void OpenCard(HistoryRow row)
    {
        if (row.CardId is not { } id) return;
        try
        {
            if (catalog.Get(id) is null) { LibraryDialog.Inform(this, "Карточка недоступна", "Этой книги больше нет в каталоге."); return; }
            SelectedBook = id;
            DialogResult = true;
        }
        catch (Exception error) { LibraryDialog.Inform(this, "Не удалось открыть карточку", error.Message); }
    }

    private void EventDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && e.OriginalSource is DependencyObject source &&
            ItemsControl.ContainerFromElement(Events, source) is ListBoxItem { DataContext: HistoryRow row })
            OpenCard(row);
    }

    private sealed record KindChoice(ActivityKind? Kind, string Label);
    private sealed record MetricFace(string Count, string Label, string Icon);

    private sealed record HistoryRow(LibraryActivity Event, bool ShowDay)
    {
        public Guid? CardId => Event.CanOpenCard ? Event.BookId : null;
        public Visibility CardLinkVisibility => CardId.HasValue ? Visibility.Visible : Visibility.Collapsed;
        public Visibility BatchVisibility => Event.Kind == ActivityKind.ImportBatch && Event.BatchId.HasValue ? Visibility.Visible : Visibility.Collapsed;
        public string CardLinkName => $"Открыть карточку: {Title}";
        public string DayHeading => Event.At.LocalDateTime.ToString("d MMMM yyyy", Russian);
        public Visibility DayVisibility => ShowDay ? Visibility.Visible : Visibility.Collapsed;
        public string Time => Event.At.LocalDateTime.ToString("HH:mm", CultureInfo.CurrentCulture);
        public string Title => Event.Kind switch { ActivityKind.Restored => "Каталог из резервной копии", ActivityKind.ImportBatch => "Массовый импорт из Литрес", _ => Event.Title };
        public string Details => string.Join(" · ", new[] { Event.Authors, Event.Kind == ActivityKind.Restored ? $"Карточек: {Event.Detail}" : Event.Detail }.Where(s => s.Length > 0));
        public Visibility DetailVisibility => Details.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        public string Icon => Event.Kind switch
        {
            ActivityKind.StatusChanged => CheckIcon,
            ActivityKind.AttachmentAdded or ActivityKind.AttachmentRemoved or ActivityKind.AttachmentRelinked => FileIcon,
            ActivityKind.Edited => "M3,10 L10,3 13,6 6,13 H3 Z M8,5 L11,8",
            ActivityKind.Deleted => "M3,5 H13 M6,5 V3 H10 V5 M4,5 L5,13 H11 L12,5",
            ActivityKind.ImportBatch or ActivityKind.Imported => "M8,2 V10 M4,6 L8,10 12,6 M3,12 V14 H13 V12",
            ActivityKind.Restored => "M4,4 A5,5 0 1 1 3,9 M4,1 V5 H8",
            _ => BookIcon
        };
        public string Action => Event.Kind switch
        {
            ActivityKind.Added => "Добавлена книга", ActivityKind.Imported => "Импортирована книга",
            ActivityKind.StatusChanged => $"Статус: {StatusChoice.LabelFor(Event.Status ?? ReadingStatus.Planned)}",
            ActivityKind.AttachmentAdded => "Добавлено вложение", ActivityKind.AttachmentRemoved => "Убрано вложение",
            ActivityKind.AttachmentRelinked => "Исправлен путь к вложению", ActivityKind.ImportBatch => "Импорт из Литрес",
            ActivityKind.Edited => "Изменена карточка", ActivityKind.Deleted => "Удалена книга", _ => "Восстановлен каталог"
        };
    }
}
