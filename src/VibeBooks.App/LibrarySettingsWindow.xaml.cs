using System.IO;
using System.Windows;
using Microsoft.Win32;

namespace VibeBooks.App;

internal partial class LibrarySettingsWindow : Window
{
    private readonly Action<LibraryOptions> save;
    private readonly Func<string, Task<string>> backup;
    private readonly Func<Window, Task>? checkUpdates;
    private readonly Func<Window, Task>? checkAttachments;
    private readonly Func<string, Task<int>> restore;
    private bool busy;

    public LibrarySettingsWindow(Window owner, LibraryOptions options, Action<LibraryOptions> save, Func<string, Task<string>> backup,
        Func<string, Task<int>> restore, Func<Window, Task>? checkUpdates = null, Func<Window, Task>? checkAttachments = null)
    {
        InitializeComponent();
        Owner = owner;
        this.save = save;
        this.backup = backup;
        this.restore = restore;
        this.checkUpdates = checkUpdates;
        this.checkAttachments = checkAttachments;
        CheckAttachmentsButton.IsEnabled = checkAttachments is not null;
        VersionText.Text = $"Версия {GitHubUpdates.Current}";
        UpdateButton.IsEnabled = checkUpdates is not null;
        MaxHeight = SystemParameters.WorkArea.Height;
        BooksPath.Text = options.BooksFolder;
        BackupPath.Text = options.BackupFolder;
        SourceInitialized += (_, _) => MainWindow.ApplyDarkTitleBar(this);
        Closing += (_, e) => e.Cancel = busy;
    }

    private async void RestoreClick(object sender, RoutedEventArgs e)
    {
        if (busy) return;
        var picker = new OpenFileDialog { Title = "Выберите резервную копию каталога", Filter = "Резервные копии (*.db)|*.db", CheckFileExists = true };
        if (Directory.Exists(BackupPath.Text)) picker.InitialDirectory = BackupPath.Text;
        if (picker.ShowDialog(this) != true) return;
        if (!LibraryDialog.ConfirmDelete(this, "Заменить текущий каталог?",
            $"Копия: {Path.GetFileName(picker.FileName)}\n\nТекущие карточки и полки будут заменены. Если в копии есть история, она тоже заменит текущую. Сначала сохраните резервную копию, если нужно сохранить текущее состояние. Файлы книг и обложки не изменятся.", "Заменить каталог")) return;

        busy = true;
        LayoutRoot.IsEnabled = false;
        ShowFeedback("Проверяем и восстанавливаем каталог…", "");
        try { ShowFeedback("Каталог восстановлен", $"Карточек в восстановленном каталоге: {await restore(picker.FileName):N0}."); }
        catch (Exception error) { ShowFeedback("Не удалось восстановить каталог", error.Message, isError: true); }
        finally { busy = false; LayoutRoot.IsEnabled = true; RestoreCopy.Focus(); }
    }

    private async void CheckUpdatesClick(object sender, RoutedEventArgs e)
    {
        if (checkUpdates is null || busy) return;
        UpdateButton.IsEnabled = false;
        try { await checkUpdates(this); }
        finally { UpdateButton.IsEnabled = true; }
    }

    private void BrowseBooks(object sender, RoutedEventArgs e) => Browse(BooksPath, "Папка файлов книг");
    private async void CheckAttachmentsClick(object sender, RoutedEventArgs e)
    {
        if (!busy && checkAttachments is not null) await checkAttachments(this);
    }
    private void BrowseBackups(object sender, RoutedEventArgs e) => Browse(BackupPath, "Папка резервных копий");

    private void Browse(System.Windows.Controls.TextBox input, string title)
    {
        var dialog = new OpenFolderDialog { Title = title };
        if (Directory.Exists(input.Text)) dialog.InitialDirectory = input.Text;
        if (dialog.ShowDialog(this) == true) input.Text = dialog.FolderName;
    }

    private async void BackupClick(object sender, RoutedEventArgs e)
    {
        if (busy) return;
        busy = true;
        LayoutRoot.IsEnabled = false;
        ShowFeedback("Создаём резервную копию…", "");
        try { ShowFeedback("Копия создана", await backup(Absolute(BackupPath.Text))); }
        catch (Exception error) { ShowFeedback("Не удалось создать копию", error.Message, isError: true); }
        finally { busy = false; LayoutRoot.IsEnabled = true; CreateCopy.Focus(); }
    }

    private void ShowFeedback(string title, string details, bool isError = false)
    {
        Feedback.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, isError ? "DangerSoft" : "AccentSoft");
        FeedbackTitle.SetResourceReference(ForegroundProperty, isError ? "Danger" : "Ink");
        FeedbackTitle.Text = title;
        FeedbackPath.Text = details;
        FeedbackPath.Visibility = details.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        Feedback.Visibility = Visibility.Visible;
    }

    private void SaveClick(object sender, RoutedEventArgs e)
    {
        if (busy) return;
        try
        {
            var bookPath = Absolute(BooksPath.Text);
            var backupPath = Absolute(BackupPath.Text);
            Directory.CreateDirectory(bookPath);
            Directory.CreateDirectory(backupPath);
            save(new(bookPath, backupPath));
            DialogResult = true;
        }
        catch (Exception error) { LibraryDialog.Inform(this, "Не удалось сохранить настройки", error.Message); }
    }

    private static string Absolute(string path) => Path.IsPathFullyQualified(path.Trim())
        ? Path.GetFullPath(path.Trim()) : throw new ArgumentException("Укажите полный путь к папке.");
}
