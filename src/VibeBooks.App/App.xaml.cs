using System.IO;
using System.Net.Http;
using System.Windows;
using VibeBooks.Metadata;

namespace VibeBooks.App;

public partial class App : Application
{
    private readonly HttpClient metadataClient = new() { Timeout = TimeSpan.FromSeconds(15) };
    private FileStream? libraryLock;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args is [GitHubUpdates.ApplyArgument, ..])
        {
            try { GitHubUpdates.Apply(e.Args); Shutdown(); }
            catch (Exception error)
            {
                MessageBox.Show(error.Message, "Не удалось установить обновление VibeBooks", MessageBoxButton.OK, MessageBoxImage.Error);
                Shutdown(1);
            }
            return;
        }
        try
        {
            var legacy = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VibeBooks");
            var folder = PortableLibrary.Folder;
            GitHubUpdates.Finish(e.Args, folder);
            try { libraryLock = PortableLibrary.Lock(folder); }
            catch (IOException error) when ((error.HResult & 0xFFFF) == 32)
            {
                MessageBox.Show("Эта библиотека уже открыта в другом окне VibeBooks.", "VibeBooks");
                Shutdown(1);
                return;
            }
            metadataClient.DefaultRequestHeaders.UserAgent.ParseAdd($"VibeBooks/{typeof(App).Assembly.GetName().Version!.ToString(3)}");
            var window = new MainWindow(PortableLibrary.Open(folder, legacy), [new OpenLibrarySource(metadataClient)], folder, autoCheckUpdates: e.Args is not ["--updated", ..]);
            if (e.Args is ["--bookshelf"]) window.ShowBookshelf();
            MainWindow = window;
            window.Show();
        }
        catch (Exception error)
        {
            MessageBox.Show($"Не удалось открыть каталог. Убедитесь, что папка программы доступна для записи.\n\n{error.Message}", "VibeBooks", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        metadataClient.Dispose();
        libraryLock?.Dispose();
        base.OnExit(e);
    }
}
