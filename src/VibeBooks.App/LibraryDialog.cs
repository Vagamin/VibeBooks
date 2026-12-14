using System.Windows;
using System.Windows.Controls;

namespace VibeBooks.App;

internal sealed class LibraryDialog : Window
{
    private LibraryDialog(Window owner, string title, string message, string? confirmLabel = null, bool danger = false, string? releasePage = null)
    {
        var confirmation = confirmLabel is not null;
        Owner = owner;
        Title = title;
        Style = (Style)FindResource("LibraryWindow");
        Width = 450;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SourceInitialized += (_, _) => MainWindow.ApplyDarkTitleBar(this);

        var layout = new DockPanel();
        Content = layout;
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var footer = new Border { Style = (Style)FindResource("DialogFooter"), Child = actions };
        DockPanel.SetDock(footer, Dock.Bottom);
        layout.Children.Add(footer);
        var body = new StackPanel { Margin = new Thickness(24, 20, 24, 20) };
        layout.Children.Add(body);
        body.Children.Add(new TextBlock { Text = title, Style = (Style)FindResource("ScreenTitle") });
        var text = new TextBlock { Text = message, Style = (Style)FindResource("SupportingText") };
        body.Children.Add(new ScrollViewer { Content = text, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 200, Margin = new Thickness(0, 8, 0, 0) });
        if (releasePage is not null)
        {
            var link = new Button { Content = "Подробнее на GitHub", Style = (Style)FindResource("OpenLink"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0) };
            link.Click += (_, _) =>
            {
                try { using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(releasePage) { UseShellExecute = true }); }
                catch (Exception error) { Inform(this, "Не удалось открыть GitHub", error.Message); }
            };
            body.Children.Add(link);
        }
        var close = new Button { Content = confirmation ? "Отмена" : "Понятно", IsCancel = true, IsDefault = true, MinWidth = 90 };
        if (!confirmation) close.Style = (Style)FindResource("Primary");
        actions.Children.Add(close);
        if (!confirmation) return;
        var confirm = new Button { Content = confirmLabel, MinWidth = 90, Margin = new Thickness(8, 0, 0, 0) };
        confirm.Style = (Style)FindResource(danger ? "DangerButton" : "Primary");
        confirm.Click += (_, _) => DialogResult = true;
        actions.Children.Add(confirm);
    }

    public static void Inform(Window owner, string title, string text) => new LibraryDialog(owner, title, text).ShowDialog();
    public static bool ConfirmDelete(Window owner, string title, string text, string confirmLabel = "Удалить") => new LibraryDialog(owner, title, text, confirmLabel, danger: true).ShowDialog() == true;
    public static bool Confirm(Window owner, string title, string text, string confirmLabel) => new LibraryDialog(owner, title, text, confirmLabel).ShowDialog() == true;
    public static bool ConfirmUpdate(Window owner, GitHubUpdates.Release release, string message, string confirmLabel) =>
        new LibraryDialog(owner, $"Доступна версия {release.Version}", $"{message}\n\nЧто изменилось\n{release.Notes}", confirmLabel, releasePage: release.Page).ShowDialog() == true;
}
