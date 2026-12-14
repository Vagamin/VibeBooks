using System.Windows;
using VibeBooks.Core;

namespace VibeBooks.App;

public partial class StatisticsWindow : Window
{
    public StatisticsWindow(CatalogStatistics statistics)
    {
        InitializeComponent();
        SourceInitialized += (_, _) => MainWindow.ApplyDarkTitleBar(this);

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
