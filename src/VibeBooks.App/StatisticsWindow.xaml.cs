using System.Windows;
using VibeBooks.Core;

namespace VibeBooks.App;

public partial class StatisticsWindow : Window
{
    private readonly List<BookListItem[]> series = [];

    private void SeriesChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (SeriesPicker.SelectedIndex < 0) return;
        var rows = new List<string>();
        int previous = 0;
        foreach (var book in series[SeriesPicker.SelectedIndex])
        {
            if (int.TryParse(book.SeriesNumber, out int number) && number > previous)
            {
                if (number - previous > 1) rows.Add($"Нет в каталоге: {previous + 1}–{number - 1}");
                previous = number;
            }
            rows.Add($"{book.SeriesNumber} · {book.Title} — {StatusChoice.LabelFor(book.Status)}");
        }
        Volumes.ItemsSource = rows;
    }

    public StatisticsWindow(CatalogStatistics statistics, IReadOnlyList<BookListItem>? books = null)
    {
        InitializeComponent();
        SourceInitialized += (_, _) => MainWindow.ApplyDarkTitleBar(this);

        books ??= [];
        long pages = books.Sum(b => (long)(b.Pages ?? 0));
        long read = books.Where(b => b.Status == ReadingStatus.Finished).Sum(b => (long)(b.Pages ?? 0));
        PageTotals.Text = $"Страниц в прочитанных книгах: {read:N0} из {pages:N0} известных";
        foreach (var group in books.Where(b => b.Series.Length > 0).GroupBy(b => b.Series, StringComparer.CurrentCultureIgnoreCase).OrderBy(g => g.Key))
        {
            var ordered = group.OrderBy(b => decimal.TryParse(b.SeriesNumber.Replace(',', '.'), System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : decimal.MaxValue).ThenBy(b => b.Title).ToArray();
            series.Add(ordered);
            SeriesPicker.Items.Add($"{group.Key} · прочитано {ordered.Count(b => b.Status == ReadingStatus.Finished)} из {ordered.Length}");
        }
        if (series.Count > 0) SeriesPicker.SelectedIndex = 0;
        else SeriesPicker.Visibility = Volumes.Visibility = Visibility.Collapsed;
        int total = statistics.Total;
        TotalBooksText.Text = total.ToString("N0");
        WithFilesText.Text = statistics.WithFiles.ToString("N0");

        int reading = statistics.Reading;
        int planned = statistics.Planned;
        int finished = statistics.Finished;

        ReadingCount.Text = reading.ToString();
        PlannedCount.Text = planned.ToString();
        FinishedCount.Text = finished.ToString();

        if (total > 0)
        {
            ReadingPercent.Text = $" ({(double)reading * 100 / total:0}%)";
            PlannedPercent.Text = $" ({(double)planned * 100 / total:0}%)";
            FinishedPercent.Text = $" ({(double)finished * 100 / total:0}%)";

            ReadingBar.Maximum = total;
            ReadingBar.Value = reading;

            PlannedBar.Maximum = total;
            PlannedBar.Value = planned;

            FinishedBar.Maximum = total;
            FinishedBar.Value = finished;
        }
    }

    private void CloseClick(object sender, RoutedEventArgs e) => Close();
}
