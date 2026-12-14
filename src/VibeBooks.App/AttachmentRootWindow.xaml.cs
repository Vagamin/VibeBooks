using System.IO;
using System.Windows;
using Microsoft.Win32;

namespace VibeBooks.App;

internal partial class AttachmentRootWindow : Window
{
    public string OldRoot { get; private set; } = "";
    public string NewRoot { get; private set; } = "";

    public AttachmentRootWindow(string oldRoot)
    {
        InitializeComponent();
        OldPath.Text = oldRoot;
        SourceInitialized += (_, _) => MainWindow.ApplyDarkTitleBar(this);
    }

    private void BrowseClick(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFolderDialog { Title = "Новая папка вложений" };
        if (picker.ShowDialog(this) == true) NewPath.Text = picker.FolderName;
    }

    private void ConfirmClick(object sender, RoutedEventArgs e)
    {
        try
        {
            OldRoot = Absolute(OldPath.Text);
            NewRoot = Absolute(NewPath.Text);
            if (!Directory.Exists(NewRoot)) throw new ArgumentException("Новая папка недоступна.");
            if (string.Equals(OldRoot, NewRoot, StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("Старая и новая папки совпадают.");
            DialogResult = true;
        }
        catch (Exception error) { LibraryDialog.Inform(this, "Проверьте папки", error.Message); }
    }

    private static string Absolute(string path) => Path.IsPathFullyQualified(path.Trim())
        ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(path.Trim())) : throw new ArgumentException("Укажите полные пути к обеим папкам.");
}
