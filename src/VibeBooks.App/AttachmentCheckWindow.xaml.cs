using System.ComponentModel;
using System.IO;
using System.Windows;
using Microsoft.Win32;
using VibeBooks.Core;

namespace VibeBooks.App;

internal partial class AttachmentCheckWindow : Window
{
    private readonly ICatalog catalog;
    private readonly string dataFolder;
    private Row[] rows = [];
    private Row[] externalRows = [];
    private bool busy;
    private bool closed;
    private int external;

    public AttachmentCheckWindow(ICatalog catalog, string dataFolder)
    {
        this.catalog = catalog;
        this.dataFolder = dataFolder;
        InitializeComponent();
        SourceInitialized += (_, _) => MainWindow.ApplyDarkTitleBar(this);
        Closing += (_, e) => e.Cancel = busy;
        Closed += (_, _) => closed = true;
        Loaded += async (_, _) => await Scan();
    }

    private async Task Scan()
    {
        Summary.Text = "Проверяем доступность путей…";
        try
        {
            var result = await Task.Run(() =>
            {
                var files = catalog.GetAttachments();
                var all = files.Select(a => new Row(a, !Exists(a.File, a.File.Path))).ToArray();
                return (all.Where(a => a.IsMissing).ToArray(), all.Where(a => RelativeInside(dataFolder, a.OldPath) is null).ToArray());
            });
            if (closed) return;
            (rows, externalRows) = result;
            external = externalRows.Length;
            ViewChanged(this, new RoutedEventArgs());
        }
        catch (Exception error) { if (!closed) Summary.Text = $"Не удалось проверить пути: {error.Message}"; }
    }

    private static bool Exists(BookFile file, string path) => file.IsFolder ? Directory.Exists(path) : File.Exists(path);

    private static string? RelativeInside(string root, string path)
    {
        if (!Path.IsPathFullyQualified(path)) return null;
        var relative = Path.GetRelativePath(root, path);
        return Path.IsPathRooted(relative) || relative == ".." || relative.StartsWith("..\\", StringComparison.Ordinal) || relative.StartsWith("../", StringComparison.Ordinal) ? null : relative;
    }

    private void MissingSelected(object sender, RoutedEventArgs e) => UpdateButtons();
    private void ViewChanged(object sender, RoutedEventArgs e)
    {
        Missing.ItemsSource = ShowExternal.IsChecked == true ? externalRows : rows;
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        var selected = Missing.SelectedItem as Row;
        var pending = rows.Count(r => r.NewPath is not null);
        Choose.IsEnabled = MoveRoot.IsEnabled = !busy && selected?.IsMissing == true;
        ShowExternal.IsEnabled = !busy;
        Undo.IsEnabled = !busy && selected?.NewPath is not null;
        Apply.IsEnabled = !busy && pending > 0;
        Summary.Text = $"Недоступно: {rows.Length:N0} · На замену: {pending:N0} · Вне папки данных: {external:N0}";
    }

    private void ChooseClick(object sender, RoutedEventArgs e)
    {
        if (Missing.SelectedItem is not Row row) return;
        if (row.Item.File.IsFolder)
        {
            var picker = new OpenFolderDialog { Title = "Новый путь к папке" };
            if (picker.ShowDialog(this) == true) row.SetPath(picker.FolderName);
        }
        else
        {
            var picker = new OpenFileDialog { Title = "Новый путь к файлу", Filter = AttachmentFormats.Filter, CheckFileExists = true };
            if (picker.ShowDialog(this) == true && AttachmentFormats.IsSupported(picker.FileName)) row.SetPath(picker.FileName);
        }
        UpdateButtons();
    }

    private async void MoveRootClick(object sender, RoutedEventArgs e)
    {
        if (Missing.SelectedItem is not Row row) return;
        var oldFolder = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(row.OldPath));
        if (oldFolder is null) return;
        // The old folder may no longer exist, so offer editable text rather than a folder picker for it.
        var rootPicker = new AttachmentRootWindow(oldFolder) { Owner = this };
        if (rootPicker.ShowDialog() != true) return;
        busy = true;
        UpdateButtons();
        Summary.Text = "Ищем вложения по новым путям…";
        var found = 0;
        string? failure = null;
        try
        {
            var candidates = await Task.Run(() => rows.Select(r =>
            {
                var relative = RelativeInside(rootPicker.OldRoot, r.OldPath);
                var candidate = relative is null ? null : Path.GetFullPath(Path.Combine(rootPicker.NewRoot, relative));
                return (Row: r, Path: candidate is not null && Exists(r.Item.File, candidate) ? candidate : null);
            }).Where(x => x.Path is not null).ToArray());
            found = candidates.Length;
            foreach (var match in candidates) match.Row.SetPath(match.Path);
        }
        catch (Exception error) { failure = error.Message; }
        finally { busy = false; UpdateButtons(); }
        if (failure is not null) LibraryDialog.Inform(this, "Не удалось проверить замену", failure);
        else if (found == 0) LibraryDialog.Inform(this, "Совпадений нет", "Ни одно недоступное вложение не найдено под новой папкой с тем же относительным путём.");
    }

    private void UndoClick(object sender, RoutedEventArgs e)
    {
        if (Missing.SelectedItem is Row row) row.SetPath(null);
        UpdateButtons();
    }

    private async void ApplyClick(object sender, RoutedEventArgs e)
    {
        var repairs = rows.Where(r => r.NewPath is not null).Select(r => new AttachmentRepair(r.Item, r.NewPath!)).ToArray();
        if (busy || repairs.Length == 0) return;
        busy = true;
        UpdateButtons();
        try
        {
            await Task.Run(() => catalog.RepairAttachments(repairs));
            busy = false;
            DialogResult = true;
        }
        catch (Exception error) { LibraryDialog.Inform(this, "Пути не изменены", error.Message); }
        finally { busy = false; if (!closed) UpdateButtons(); }
    }

    private sealed class Row(CatalogAttachment item, bool isMissing) : INotifyPropertyChanged
    {
        public CatalogAttachment Item { get; } = item;
        public bool IsMissing { get; } = isMissing;
        public string BookTitle => Item.BookTitle;
        public string OldPath => Item.File.Path;
        public string? NewPath { get; private set; }
        public string Preview => NewPath is null ? "" : $"Новый путь: {NewPath}";
        public event PropertyChangedEventHandler? PropertyChanged;
        public void SetPath(string? path)
        {
            NewPath = path;
            PropertyChanged?.Invoke(this, new(nameof(Preview)));
        }
    }
}
