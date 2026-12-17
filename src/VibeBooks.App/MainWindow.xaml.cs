using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Windows.Controls.Primitives;
using System.Globalization;
using System.Windows.Media;
using VibeBooks.Core;
using VibeBooks.Metadata;

namespace VibeBooks.App;

public partial class MainWindow : Window
{
    private readonly ICatalog catalog;
    private readonly string dataFolder;
    private readonly LibraryPreferences preferences;
    private LibraryOptions options;
    private bool batchMode;
    private readonly List<(IMetadataSource Source, MenuItem Toggle)> metadataSources = [];
    private readonly DispatcherTimer searchTimer = new() { Interval = TimeSpan.FromMilliseconds(180) };
    private int searchVersion;
    private Book? current;
    private bool ready;
    private bool updatingList;
    private int coverVersion;
    private readonly ThemeManager theme;
    private bool checkingUpdates;
    private bool windowClosed;

    public MainWindow(ICatalog catalog, IReadOnlyList<IMetadataSource> sources, string dataFolder, bool autoCheckUpdates = false)
    {
        this.catalog = catalog;
        this.dataFolder = dataFolder;
        preferences = new(dataFolder);
        options = preferences.Load();
        theme = new ThemeManager(dataFolder);
        theme.Initialize();
        InitializeComponent();
        InitializeShelf();
        ((System.Collections.Specialized.INotifyCollectionChanged)BookList.Items).CollectionChanged += (_,_) =>
            Dispatcher.InvokeAsync(SyncGpuShelf, DispatcherPriority.Loaded);
        ShelfScale.ValueChanged += (_,_) => SendShelfScale();
        Closed += (_,_) => ReleaseGpuShelf();
        BookList.AddHandler(MouseLeftButtonUpEvent, new MouseButtonEventHandler(GalleryClick), true);
        BookList.PreviewKeyDown += GalleryKey;
        UpdateThemeButton();
        foreach (var source in sources)
        {
            var disabledFlag = Path.Combine(dataFolder, $"{source.Id}.disabled");
            var toggle = new MenuItem { Header = source.Name, IsCheckable = true, IsChecked = !File.Exists(disabledFlag) };
            toggle.Click += (_, _) => ToggleMetadata(toggle, disabledFlag);
            metadataSources.Add((source, toggle));
            MetadataMenu.Items.Add(toggle);
        }
        StatusFilter.ItemsSource = new[] { new StatusChoice(null, "Статус: все") }.Concat(StatusChoice.Values.Select(choice => choice with { Label = $"Статус: {choice.Label.ToLowerInvariant()}" }));
        StatusFilter.SelectedIndex = 0;
        GenreFilter.Items.Add("Жанр: все");
        GenreFilter.SelectedIndex = 0;
        ShelfFilter.Items.Add("Полки");
        ShelfFilter.SelectedIndex = 0;
        SourceInitialized += (_, _) => UpdateTitleBarTheme();
        searchTimer.Tick += async (_, _) => { searchTimer.Stop(); await RefreshAsync(); };
        ready = true;
        Loaded += async (_, _) =>
        {
            UpdateTitleBarTheme();
            await Task.WhenAll(RefreshAsync(), UpdateGenresAsync());
            if (autoCheckUpdates && GitHubUpdates.CanInstall && !windowClosed) await CheckUpdatesAsync(this, manual: false);
        };
        Closed += (_, _) => { windowClosed = true; searchTimer.Stop(); searchVersion++; coverVersion++; };
    }

    private void ShowSettings(object sender, RoutedEventArgs e)
    {
        new LibrarySettingsWindow(this, options, updated =>
        {
            preferences.Save(updated);
            options = updated;
        }, CreateBackupAsync, RestoreBackupAsync, owner => CheckUpdatesAsync(owner, manual: true), CheckAttachmentsAsync).ShowDialog();
    }

    private async Task CheckAttachmentsAsync(Window owner)
    {
        if (new AttachmentCheckWindow(catalog, dataFolder) { Owner = owner }.ShowDialog() == true)
            await RefreshAsync();
    }

    private async Task<int> RestoreBackupAsync(string source)
    {
        var restored = await Task.Run(() => catalog.RestoreBackup(source));
        ClearFilters();
        searchTimer.Stop();
        await UpdateGenresAsync();
        await RefreshAsync();
        return restored;
    }

    private async Task CheckUpdatesAsync(Window owner, bool manual)
    {
        if (checkingUpdates) return;
        checkingUpdates = true;
        var installing = false;
        string? download = null;
        try
        {
            var release = await GitHubUpdates.CheckAsync();
            if (windowClosed || !owner.IsVisible || (!manual && !IsActive)) return;
            if (release is null)
            {
                if (manual) LibraryDialog.Inform(owner, "Обновлений нет", $"Установлена версия {GitHubUpdates.Current}. Более свежих стабильных выпусков нет.");
                return;
            }
            if (!GitHubUpdates.CanInstall)
            {
                if (LibraryDialog.ConfirmUpdate(owner, release, "Для этой сборки нужно скачать переносимую версию с GitHub.", "Открыть GitHub"))
                    using (Process.Start(new ProcessStartInfo(release.Page) { UseShellExecute = true })) { }
                return;
            }
            if (!LibraryDialog.ConfirmUpdate(owner, release,
                $"Сейчас установлена версия {GitHubUpdates.Current}. Скачать обновление ({release.Size / 1048576d:0.#} МБ) и перезапустить VibeBooks? Библиотека и настройки останутся на месте.", "Установить")) return;
            installing = true;
            download = await ShowUpdateProgressAsync(owner, progress => GitHubUpdates.DownloadAsync(release, dataFolder, progress));
            GitHubUpdates.StartInstaller(download);
            Application.Current.Shutdown();
        }
        catch (Exception error)
        {
            if (download is not null) GitHubUpdates.TryClean(Path.GetDirectoryName(download)!);
            if ((manual || installing) && !windowClosed && owner.IsVisible)
                LibraryDialog.Inform(owner, "Не удалось обновить VibeBooks", error.Message);
        }
        finally { checkingUpdates = false; }
    }

    private async Task<string> ShowUpdateProgressAsync(Window owner, Func<IProgress<int>, Task<string>> load)
    {
        var label = new TextBlock { Text = "Загрузка обновления…", Style = (Style)FindResource("SupportingText"), Margin = new Thickness(24) };
        var progress = new Window { Owner = owner, Title = "Обновление VibeBooks", Content = label, Width = 360,
            SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Style = (Style)FindResource("LibraryWindow") };
        progress.SourceInitialized += (_, _) => ApplyDarkTitleBar(progress);
        var completion = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        progress.Closing += (_, e) => e.Cancel = !completion.Task.IsCompleted;
        progress.ContentRendered += async (_, _) =>
        {
            try { completion.SetResult(await load(new Progress<int>(value => label.Text = $"Загрузка обновления: {value}%"))); }
            catch (Exception error) { completion.SetException(error); }
            finally { progress.Close(); }
        };
        // WPF blocks owner input at the window level without applying disabled styles to its controls.
        progress.ShowDialog();
        return await completion.Task;
    }

    private Task<string> CreateBackupAsync(string folder) => Task.Run(() =>
    {
        Directory.CreateDirectory(folder);
        var name = $"VibeBooks-{DateTime.Now:yyyy-MM-dd_HH-mm-ss}-{Guid.NewGuid():N}.db";
        var destination = Path.Combine(folder, name);
        catalog.Backup(destination);
        return destination;
    });

    private void UpdateThemeButton()
    {
        ThemeIcon.Data = Geometry.Parse(theme.IsDark
            ? "M9,4 A5,5 0 1 0 9,14 A5,5 0 1 0 9,4 Z M9,1 L9,3 M9,15 L9,17 M1,9 L3,9 M15,9 L17,9 M3.3,3.3 L4.7,4.7 M13.3,13.3 L14.7,14.7 M3.3,14.7 L4.7,13.3 M13.3,4.7 L14.7,3.3"
            : "M14,2 A9,9 0 1 0 17,14 A8,8 0 0 1 14,2 Z");
        ThemeIcon.Fill = theme.IsDark ? Brushes.Transparent : (Brush)FindResource("Ink");
        ThemeIcon.Stroke = theme.IsDark ? (Brush)FindResource("Ink") : Brushes.Transparent;
        ThemeIcon.StrokeThickness = theme.IsDark ? 1.6 : 0;
        ThemeButton.ToolTip = theme.IsDark ? "Включить светлую тему" : "Включить тёмную тему";
    }

    private void ToggleTheme(object sender, RoutedEventArgs e)
    {
        try
        {
            theme.Toggle();
        }
        catch (Exception error) { ShowError(error); }
        finally { UpdateTitleBarTheme(); UpdateThemeButton(); }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("user32.dll")]
    private static extern bool RedrawWindow(IntPtr hwnd, IntPtr updateRect, IntPtr updateRegion, uint flags);

    public static void ApplyDarkTitleBar(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763)) return;
        var dark = !SystemParameters.HighContrast && window.Background is SolidColorBrush brush && brush.Color.R < 100;
        int mode = dark ? 1 : 0;
        // Windows 10 changed the immersive caption attribute in build 18985.
        int attribute = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 18985) ? 20 : 19;
        if (DwmSetWindowAttribute(hwnd, attribute, ref mode, sizeof(int)) != 0) return;

        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) && !SystemParameters.HighContrast)
        {
            if (window.Background is SolidColorBrush caption) SetCaptionColor(hwnd, 35, caption.Color);
            if (window.Foreground is SolidColorBrush text) SetCaptionColor(hwnd, 36, text.Color);
        }
        else
        {
            // Win10 owns both caption colours. Repaint the non-client frame after
            // the native caption buttons have been created, including on theme changes.
            window.Dispatcher.InvokeAsync(() =>
            {
                if (window.IsVisible && new WindowInteropHelper(window).Handle == hwnd)
                {
                    const uint invalidate = 0x0001, frame = 0x0400, noChildren = 0x0040;
                    RedrawWindow(hwnd, IntPtr.Zero, IntPtr.Zero, invalidate | frame | noChildren);
                }
            }, DispatcherPriority.Loaded);
        }
    }

    private static void SetCaptionColor(IntPtr hwnd, int attribute, Color color)
    {
        int colorRef = color.R | (color.G << 8) | (color.B << 16);
        DwmSetWindowAttribute(hwnd, attribute, ref colorRef, sizeof(int));
    }

    private void UpdateTitleBarTheme() => ApplyDarkTitleBar(this);

    private void ShowSources(object sender, RoutedEventArgs e)
    {
        MetadataMenu.PlacementTarget = SourcesButton;
        MetadataMenu.IsOpen = true;
    }

    private async void ImportLitResClick(object sender, RoutedEventArgs e)
    {
        var importer = new LitResLinksWindow(catalog, dataFolder) { Owner = this };
        importer.ShowDialog();
        if (importer.CatalogChanged && IsLoaded)
        {
            await UpdateGenresAsync();
            await RefreshAsync();
        }
    }

    private async void ShowStatistics(object sender, RoutedEventArgs e)
    {
        var button = (Button)sender;
        button.IsEnabled = false;
        try
        {
            var (statistics, books) = await Task.Run(() => (catalog.GetStatistics(), catalog.Search(string.Empty)));
            if (IsLoaded) new StatisticsWindow(statistics, books) { Owner = this }.ShowDialog();
        }
        catch (Exception error) { if (IsLoaded) ShowError(error); }
        finally { button.IsEnabled = true; }
    }

    private async void ShowHistory(object sender, RoutedEventArgs e)
    {
        var history = new LibraryHistoryWindow(catalog) { Owner = this };
        if (history.ShowDialog() != true || history.SelectedBook is not { } id) return;
        if (batchMode) ToggleBatch(sender, e);
        ClearFilters();
        searchTimer.Stop();
        await RefreshAsync(id);
        if ((ShelfView.IsChecked == true || TileView.IsChecked == true) && current?.Id == id)
        {
            shelfCardOpen = true;
            ApplyViewLayout();
        }
    }

    internal void ShowBookshelf() => ShelfView.IsChecked = true;

    private void ViewChanged(object sender, RoutedEventArgs e)
    {
        if (!ready) return;
        var shelf = ShelfView.IsChecked == true;
        var tiles = TileView.IsChecked == true;
        ShelfTools.Visibility = Show(shelf || tiles);
        DisplayButton.Visibility = Show(shelf);
        shelfCardOpen = false;
        BookList.ItemTemplate = (DataTemplate)FindResource(shelf ? "ShelfTemplate" : tiles ? "TileTemplate" : "RowTemplate");
        BookList.ItemContainerStyle = (Style)FindResource(shelf ? "ShelfContainer" : tiles ? "TileContainer" : "RowContainer");
        BookList.ItemsPanel = (ItemsPanelTemplate)FindResource(shelf ? "ShelfPanel" : tiles ? "TilePanel" : "ListPanel");
        BookList.Padding = shelf ? new Thickness(16, 8, 16, 0) : tiles ? new Thickness(8, 6, 8, 6) : new Thickness(0);
        UpdateShelfScale();
        AutomationProperties.SetName(BookList, shelf ? "Книжная полка" : "Список книг");
        ApplyViewLayout();
        ScrollViewer.SetHorizontalScrollBarVisibility(BookList, ScrollBarVisibility.Disabled);
        ScrollViewer.SetVerticalScrollBarVisibility(BookList, shelf || tiles ? ScrollBarVisibility.Visible : ScrollBarVisibility.Auto);
        if (BookList.SelectedItem is { } item) BookList.ScrollIntoView(item);
    }

    private bool shelfCardOpen;

    private void CardHeaderResized(object sender, SizeChangedEventArgs e)
    {
        if (!e.WidthChanged || e.NewSize.Width <= 0) return;
        double width = e.NewSize.Width;
        bool narrow = width < 440;
        DockPanel.SetDock(CoverSlot, narrow ? Dock.Top : Dock.Left);
        CoverSlot.HorizontalAlignment = narrow ? HorizontalAlignment.Center : HorizontalAlignment.Left;
        CoverSlot.Margin = narrow ? new Thickness(0, 0, 0, 16) : new Thickness(0, 0, 24, 0);
        CoverSlot.Width = width >= 740 ? 184 : width >= 560 ? 156 : 124;
        CoverSlot.Height = CoverSlot.Width * 1.5;
        CardTitle.FontSize = width < 560 ? 21 : 25;
    }

    private void ApplyViewLayout()
    {
        var gallery = TileView.IsChecked == true;
        var shelf = ShelfView.IsChecked == true || gallery;
        Grid.SetColumnSpan(CollectionPane, shelf ? 3 : 1);
        Grid.SetColumnSpan(CollectionBackdrop, shelf ? 3 : 1);
        Grid.SetColumn(DetailsPane, shelf ? 0 : 2);
        Grid.SetColumn(DetailsBackdrop, shelf ? 0 : 2);
        Grid.SetColumnSpan(DetailsPane, shelf ? 3 : 1);
        Grid.SetColumnSpan(DetailsBackdrop, shelf ? 3 : 1);
        CollectionSplitter.Visibility = Show(!shelf);
        CollectionPane.Visibility = CollectionBackdrop.Visibility = Show(!shelf || !shelfCardOpen);
        DetailsPane.Visibility = DetailsBackdrop.Visibility = Show(!shelf || shelfCardOpen);
        SyncGpuShelf();
        ShelfDetailHeader.Visibility = Show(shelf && shelfCardOpen);
        ShelfBack.Content = gallery ? "← К галерее" : "← К полке";
        CollectionTitle.Text = gallery ? "Галерея книг" : shelf ? "Книжная полка" : "Коллекция";
        ShelfEmpty.Visibility = Show(shelf && BookList.Items.Count == 0);
    }

    private void GalleryClick(object sender, MouseButtonEventArgs e)
    {
        if (TileView.IsChecked != true || batchMode || shelfCardOpen || Keyboard.Modifiers != ModifierKeys.None) return;
        if (e.OriginalSource is not DependencyObject source ||
            ItemsControl.ContainerFromElement(BookList, source) is not ListBoxItem { DataContext: BookRow row } ||
            !ReferenceEquals(BookList.SelectedItem, row)) return;
        OpenShelfCard(row);
        e.Handled = true;
    }

    private void GalleryKey(object sender, KeyEventArgs e)
    {
        if (TileView.IsChecked != true || batchMode || e.Key != Key.Enter || BookList.SelectedItem is not BookRow row) return;
        OpenShelfCard(row);
        e.Handled = true;
    }

    private void OpenShelfCard(BookRow row)
    {
        BookList.SelectedItem = row;
        if (current?.Id != row.Id) return;
        shelfCardOpen = true;
        ApplyViewLayout();
        ShelfBack.Focus();
    }

    private BookRow? ShelfRowAt(MouseButtonEventArgs e) =>
        ShelfView.IsChecked == true && !batchMode && e.OriginalSource is DependencyObject source &&
        ItemsControl.ContainerFromElement(BookList, source) is ListBoxItem { DataContext: BookRow row } ? row : null;

    private BookRow? inspectionPress;

    private void ShelfBookPress(object sender, MouseButtonEventArgs e)
    {
        inspectionPress = null;
        if ((Keyboard.Modifiers & ModifierKeys.Alt) != 0 && ShelfRowAt(e) is { } row)
        {
            inspectionPress = row;
            e.Handled = true;
        }
    }

    private void ShelfBookClick(object sender, MouseButtonEventArgs e)
    {
        var pressed = inspectionPress;
        inspectionPress = null;
        if (ShelfRowAt(e) is not { } row) return;
        e.Handled = true;
        if (pressed is not null)
        {
            if (ReferenceEquals(pressed, row)) InspectShelfBook(row);
        }
        else if ((Keyboard.Modifiers & ModifierKeys.Alt) != 0) InspectShelfBook(row);
        else OpenShelfCard(row);
    }

    private void ShelfBookKey(object sender, KeyEventArgs e)
    {
        if (ShelfView.IsChecked != true || batchMode || (e.Key == Key.System ? e.SystemKey : e.Key) != Key.Enter || BookList.SelectedItem is not BookRow row) return;
        e.Handled = true;
        if ((Keyboard.Modifiers & ModifierKeys.Alt) != 0) InspectShelfBook(row);
        else OpenShelfCard(row);
    }

    private void CloseShelfCard(object sender, RoutedEventArgs e)
    {
        shelfCardOpen = false;
        ApplyViewLayout();
        if (BookList.SelectedItem is { } item) BookList.ScrollIntoView(item);
        BookList.Focus();
    }

    private void ToggleBatch(object sender, RoutedEventArgs e)
    {
        batchMode = !batchMode;
        var item = BookList.SelectedItem;
        updatingList = true;
        try
        {
            if (batchMode) BookList.SelectedIndex = -1;
            else BookList.UnselectAll();
            BookList.SelectionMode = batchMode ? SelectionMode.Multiple : SelectionMode.Single;
            BookList.SelectedItem = item;
        }
        finally { updatingList = false; }
        BatchToggle.Content = batchMode ? "Готово" : "Выбрать";
        BatchBar.Visibility = Show(batchMode);
        SyncGpuShelf();
        ShowSelected();
    }

    private void SelectAllBooks(object sender, RoutedEventArgs e)
    {
        if (!batchMode || BookList.Items.Count == 0) return;
        if (BookList.SelectedItems.Count == BookList.Items.Count) BookList.UnselectAll();
        else BookList.SelectAll();
    }

    private async void DeleteSelectedBooks(object sender, RoutedEventArgs e)
    {
        var ids = BookList.SelectedItems.OfType<BookRow>().Select(row => row.Id).ToArray();
        if (!batchMode || ids.Length == 0 || !LibraryDialog.ConfirmDelete(this, "Пакетное удаление",
            $"Удалить выбранные книги из каталога ({ids.Length:N0})? Файлы книг останутся на диске.")) return;
        IsEnabled = false;
        try
        {
            await Task.Run(() => catalog.DeleteMany(ids));
            await UpdateGenresAsync();
            await RefreshAsync();
        }
        catch (Exception error) { ShowError(error); }
        finally { IsEnabled = true; }
    }

    private void CollectionLayoutChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged && sender is Grid layout)
            LeftCol.MaxWidth = Math.Max(LeftCol.MinWidth, e.NewSize.Width - layout.ColumnDefinitions[1].ActualWidth - layout.ColumnDefinitions[2].MinWidth);
    }

    private async void WindowKeyDown(object sender, KeyEventArgs e)
    {
        if (shelfZoom is not null)
        {
            if (e.Key == Key.Escape) CloseShelfZoom();
            e.Handled = e.Key != Key.System;
            return;
        }
        if (e.Key == Key.Escape && shelfCardOpen)
        {
            e.Handled = true;
            CloseShelfCard(sender, e);
            return;
        }
        if (e.Key == Key.F8 && !e.IsRepeat && ShelfView.IsChecked == true) { e.Handled = true; CompareShelf(sender, e); return; }
        if (!e.IsRepeat && (e.Key == Key.F11 || (displayMode && e.Key == Key.Escape)))
        {
            ShowDisplay(sender, e);
            e.Handled = true;
            return;
        }
        if (Keyboard.Modifiers != ModifierKeys.Control || e.IsRepeat) return;
        if (e.Key == Key.F)
        {
            e.Handled = true;
            SearchBox.Focus();
            SearchBox.SelectAll();
        }
        else if (e.Key == Key.N)
        {
            e.Handled = true;
            await EditAsync(new Book(), true);
        }
    }

    private readonly Dictionary<string, LinkedListNode<(string Path, BitmapImage Cover)>> thumbnails = new(StringComparer.OrdinalIgnoreCase);
    private readonly LinkedList<(string Path, BitmapImage Cover)> recentCovers = new();
    private long thumbnailBytes;
    private const long ThumbnailBudget = 56L * 1024 * 1024;
    private readonly Dictionary<string, Task<BitmapImage?>> thumbnailLoads = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim thumbnailWorkers = new(4);
    private void ThumbnailChanged(object sender, DependencyPropertyChangedEventArgs e) { if (((Image)sender).IsLoaded) LoadThumbnail(sender, e: null); }
    private readonly Dictionary<Image, string> requestedCovers = new();
    private readonly Dictionary<string, int> coverDemand = new(StringComparer.OrdinalIgnoreCase);
    private void ReleaseCover(Image image)
    {
        if (requestedCovers.Remove(image, out var path) && --coverDemand[path] == 0)
            coverDemand.Remove(path);
    }

    private void UnloadThumbnail(object sender, RoutedEventArgs e)
    {
        var image = (Image)sender;
        ReleaseCover(image);
        image.Source = null;
    }
    private readonly System.Threading.SemaphoreSlim galleryDecoders = new(3);
    private readonly Dictionary<(string Path, int Width, long Stamp), WeakReference<BitmapImage>> galleryImages = new();

    private async Task LoadGalleryCover(Image image, BookRow row, string path)
    {
        // Decode for the largest supported tile so dragging the slider never starts new IO.
        int width = Math.Clamp((int)Math.Ceiling(256 * VisualTreeHelper.GetDpi(image).DpiScaleX), 384, 768);
        bool Current() => !windowClosed && image.IsLoaded && ReferenceEquals(image.DataContext, row);
        image.Source = null;
        await Dispatcher.Yield(DispatcherPriority.Background);
        if (!Current()) return;
        await galleryDecoders.WaitAsync();
        try
        {
            if (!Current()) return;
            long stamp = await Task.Run(() => File.GetLastWriteTimeUtc(path).Ticks);
            if (!Current()) return;
            var key = (path, width, stamp);
            if (!galleryImages.TryGetValue(key, out var weak) || !weak.TryGetTarget(out var bitmap))
            {
                bitmap = await Task.Run(() => Covers.Load(path, width));
                if (!Current()) return;
                if (galleryImages.Count >= 512) galleryImages.Clear();
                galleryImages[key] = new WeakReference<BitmapImage>(bitmap);
            }
            image.Source = bitmap;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or FormatException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            System.Diagnostics.Trace.WriteLine(ex.Message);
        }
        finally { galleryDecoders.Release(); }
    }
    private async void LoadThumbnail(object sender, RoutedEventArgs? e)
    {
        var image = (Image)sender;
        ReleaseCover(image);
        if (image.DataContext is not BookRow { CoverPath: { } path } row)
        {
            image.Source = null;
            return;
        }
        if (shelfZoom is { } zoom && zoom.IsAncestorOf(image))
        {
            if (zoomSource?.Cover is { } visibleCover) image.Source = visibleCover;
            try
            {
                await Dispatcher.Yield(DispatcherPriority.Background);
                if (windowClosed || zoomClosing || shelfZoom != zoom || !image.IsLoaded) return;
                var detailed = await Task.Run(() => Covers.Load(path, 720));
                if (image.IsLoaded && ReferenceEquals(image.DataContext, row)) image.Source = detailed;
            }
            catch (Exception) { /* The same generated jacket remains visible if artwork is unavailable. */ }
            return;
        }
        if (image.Name == "GalleryCover")
        {
            await LoadGalleryCover(image, row, path);
            return;
        }
        if (thumbnails.TryGetValue(path, out var cached))
        {
            recentCovers.Remove(cached);
            recentCovers.AddFirst(cached);
            image.Source = cached.Value.Cover;
            return;
        }
        image.Source = null;
        requestedCovers[image] = path;
        coverDemand[path] = coverDemand.GetValueOrDefault(path) + 1;
        // Coalesce rapid container recycling before queueing file IO.
        await Dispatcher.Yield(DispatcherPriority.Background);
        if (windowClosed || !image.IsLoaded || !ReferenceEquals(image.DataContext, row)) return;
        BitmapImage? cover;
        if (thumbnails.TryGetValue(path, out cached)) cover = cached.Value.Cover;
        else
        {
            if (!thumbnailLoads.TryGetValue(path, out var pending))
                thumbnailLoads[path] = pending = DecodeThumbnailAsync(path);
            try { cover = await pending; }
            catch (Exception) { if (ReferenceEquals(image.DataContext, row)) ReleaseCover(image); return; }
            finally { if (thumbnailLoads.GetValueOrDefault(path) == pending) thumbnailLoads.Remove(path); }
        }
        if (image.IsLoaded && ReferenceEquals(image.DataContext, row))
        {
            ReleaseCover(image);
            if (cover != null) image.Source = cover;
        }
    }

    private async Task<BitmapImage?> DecodeThumbnailAsync(string path)
    {
        await thumbnailWorkers.WaitAsync();
        try
        {
            // The last consumer may have scrolled offscreen while waiting for a worker.
            if (windowClosed || !coverDemand.ContainsKey(path))
                return null;
            var cover = await Task.Run(() => Covers.Load(path, 432));
            if (windowClosed || !coverDemand.ContainsKey(path)) return null;
            static long Bytes(BitmapImage bitmap) => (long)bitmap.PixelWidth * bitmap.PixelHeight * 4;
            thumbnailBytes += Bytes(cover);
            thumbnails[path] = recentCovers.AddFirst((path, cover));
            while ((thumbnailBytes > ThumbnailBudget || thumbnails.Count > 160) && recentCovers.Last is { } oldest)
            {
                thumbnailBytes -= Bytes(oldest.Value.Cover);
                thumbnails.Remove(oldest.Value.Path);
                recentCovers.RemoveLast();
            }
            return cover;
        }
        finally { thumbnailWorkers.Release(); }
    }

    private static string[] SplitGenres(string genres) => genres.Split([',', ';', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    private int genreVersion;
    private async Task UpdateGenresAsync()
    {
        var version = ++genreVersion;
        try
        {
            var (names, shelves) = await Task.Run(() => (catalog.GetGenreFields().SelectMany(SplitGenres)
                .Distinct(StringComparer.CurrentCultureIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase).ToArray(),
                catalog.GetShelves().Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase).ToArray()));
            if (!IsLoaded || version != genreVersion) return;
            var selected = GenreFilter.SelectedIndex > 0 ? GenreFilter.SelectedItem as string : null;
            var shelf = ShelfFilter.SelectedIndex > 0 ? ShelfFilter.SelectedItem as string : null;
            updatingGenres = true;
            try
            {
                GenreFilter.Items.Clear();
                GenreFilter.Items.Add("Жанр: все");
                foreach (var name in names) GenreFilter.Items.Add(name);
                GenreFilter.SelectedIndex = 1 + Array.FindIndex(names, name => StringComparer.CurrentCultureIgnoreCase.Equals(name, selected));
                ShelfFilter.Items.Clear();
                ShelfFilter.Items.Add("Полки");
                foreach (var name in shelves) ShelfFilter.Items.Add(name);
                ShelfFilter.SelectedIndex = 1 + Array.FindIndex(shelves, name => StringComparer.OrdinalIgnoreCase.Equals(name, shelf));
            }
            finally { updatingGenres = false; }
        }
        catch (Exception error) { if (IsLoaded) ShowError(error); }
    }

    private bool updatingGenres;

    private void ToggleMetadata(MenuItem toggle, string disabledFlag)
    {
        try
        {
            if (toggle.IsChecked) File.Delete(disabledFlag);
            else File.WriteAllText(disabledFlag, "");
        }
        catch (Exception error)
        {
            toggle.IsChecked = !File.Exists(disabledFlag);
            ShowError(error);
        }
    }

    private void SearchChanged(object sender, RoutedEventArgs e)
    {
        if (!ready || updatingGenres) return;
        searchVersion++;
        searchTimer.Stop();
        searchTimer.Start();
    }

    private readonly SemaphoreSlim searchGate = new(1, 1);

    private async Task RefreshAsync(Guid? select = null)
    {
        var version = ++searchVersion;
        var query = SearchBox.Text.Trim();
        var status = (StatusFilter.SelectedItem as StatusChoice)?.Value;
        var genre = GenreFilter.SelectedIndex > 0 ? GenreFilter.SelectedItem as string : null;
        var shelf = ShelfFilter.SelectedIndex > 0 ? ShelfFilter.SelectedItem as string : null;
        var withFiles = WithFilesFilter.IsChecked == true;
        try
        {
            // Let only the latest queued filter request reach SQLite.
            await searchGate.WaitAsync();
            BookRow[] books;
            int total;
            try
            {
                if (version != searchVersion || windowClosed) return;
                (books, total) = await Task.Run(() =>
                {
                    var rows = catalog.Search(query, status, withFiles);
                    var matches = rows.Where(row => genre is null || SplitGenres(row.Genres).Contains(genre, StringComparer.CurrentCultureIgnoreCase))
                        .Where(row => shelf is null || row.Shelves.Contains(shelf, StringComparer.OrdinalIgnoreCase))
                        .Select(row => new BookRow(row)).ToArray();
                    return (matches, query.Length == 0 && status is null && !withFiles ? rows.Count : catalog.Count());
                });
            }
            finally { searchGate.Release(); }
            if (version != searchVersion || windowClosed) return;
            if (!batchMode) select ??= (BookList.SelectedItem as BookRow)?.Id;
            updatingList = true;
            try
            {
                BookList.ItemsSource = books;
                BookList.SelectedItem = select is Guid selectedId ? books.FirstOrDefault(book => book.Id == selectedId) : null;
            }
            finally { updatingList = false; }
            if (BookList.SelectedItem is { } item) BookList.ScrollIntoView(item);
            ResultCount.Text = books.Length == total ? $"{total:N0} {BookCountWord(total)}" : $"{books.Length:N0} из {total:N0} книг";
            var filtered = query.Length > 0 || status is not null || genre is not null || withFiles || shelf is not null;
            ShelfEmptyTitle.Text = filtered ? "На полке ничего не найдено" : "Книжная полка пока пуста";
            ShelfEmptyHint.Text = filtered ? "Измените запрос или сбросьте фильтры." : "Добавьте книги, чтобы увидеть их здесь.";
            ShelfReset.Visibility = Show(filtered);
            if (BookList.SelectedItem is null) shelfCardOpen = false;
            ApplyViewLayout();
            EmptyAddButton.Visibility = Show(books.Length == 0 && !filtered);
            ResetFiltersButton.Visibility = Show(books.Length == 0 && filtered);
            if (batchMode && books.Length > 0)
            {
                EmptyStateTitle.Text = "Пакетный выбор";
                EmptyStateHint.Text = "Щёлкайте по книгам, чтобы отметить их. При изменении поиска или фильтров выбор сбрасывается.";
            }
            else if (books.Length > 0)
            {
                EmptyStateTitle.Text = "Книга не выбрана";
                EmptyStateHint.Text = "Выберите книгу из списка слева, чтобы открыть карточку.";
            }
            else if (filtered)
            {
                EmptyStateTitle.Text = "Ничего не найдено";
                EmptyStateHint.Text = "Попробуйте изменить поисковый запрос или сбросить фильтры.";
            }
            else
            {
                EmptyStateTitle.Text = "Библиотека пуста";
                EmptyStateHint.Text = "Добавьте первую книгу или перетащите файл из Проводника.";
            }
            ShowSelected();
        }
        catch (Exception error) { if (version == searchVersion) ShowError(error); }
    }

    private void ResetFilters(object sender, RoutedEventArgs e)
    {
        ClearFilters();
        SearchBox.Focus();
    }

    private void ClearFilters()
    {
        SearchBox.Clear();
        StatusFilter.SelectedIndex = 0;
        GenreFilter.SelectedIndex = 0;
        ShelfFilter.SelectedIndex = 0;
        WithFilesFilter.IsChecked = false;
    }

    private static string BookCountWord(int count) => count % 100 is >= 11 and <= 14 ? "книг" : (count % 10) switch { 1 => "книга", >= 2 and <= 4 => "книги", _ => "книг" };

    private void SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!updatingList) ShowSelected();
    }

    private void ShowSelected()
    {
        var version = ++coverVersion;
        CardCover.Source = null;
        CardCoverButton.Visibility = Visibility.Collapsed;
        current = null;
        Card.Visibility = Visibility.Collapsed;
        EmptyState.Visibility = Visibility.Visible;
        if (batchMode)
        {
            BatchCount.Text = $"Выбрано: {BookList.SelectedItems.Count:N0}";
            var allSelected = BookList.Items.Count > 0 && BookList.SelectedItems.Count == BookList.Items.Count;
            BatchSelectAll.Content = allSelected ? "Снять выбор" : "Выбрать все";
            BatchSelectAll.ToolTip = allSelected ? "Снять отметки со всех книг текущего списка" : "Выбрать все книги текущего списка с учётом поиска и фильтров";
            BatchSelectAll.IsEnabled = BookList.Items.Count > 0;
            BatchDelete.IsEnabled = BookList.SelectedItems.Count > 0;
            if (BookList.Items.Count > 0)
            {
                EmptyStateTitle.Text = "Пакетный выбор";
                EmptyStateHint.Text = "Щёлкайте по книгам, чтобы отметить их. При изменении поиска или фильтров выбор сбрасывается.";
            }
            return;
        }
        if (BookList.Items.Count > 0)
        {
            EmptyStateTitle.Text = "Книга не выбрана";
            EmptyStateHint.Text = "Выберите книгу из списка слева, чтобы открыть карточку.";
        }
        if (BookList.SelectedItem is not BookRow item) return;
        try { current = catalog.Get(item.Id); }
        catch (Exception error) { ShowError(error); }
        if (current is not { } book) return;

        Card.DataContext = book;
        SourceLabels.ItemsSource = book.Sources;
        SourceLabels.Visibility = Show(book.Sources.Count > 0);
        CardTitle.Text = book.Title;
        CoverTitle.Text = book.Title;
        var maxWordLen = book.Title.Split([' ', '-', '—'], StringSplitOptions.RemoveEmptyEntries).Select(w => w.Length).DefaultIfEmpty(0).Max();
        CoverTitle.FontSize = maxWordLen >= 12 || book.Title.Length > 25 ? 12 : (maxWordLen >= 9 || book.Title.Length > 16 ? 13.5 : 15);
        CoverTitle.Visibility = Visibility.Visible;
        CardAuthors.Text = string.Join(" · ", new[] { book.Authors, string.IsNullOrWhiteSpace(book.Translators) ? "" : $"перевод: {book.Translators}" }.Where(value => !string.IsNullOrWhiteSpace(value)));
        CardStatus.Text = StatusChoice.LabelFor(book.Status);
        var rating = Math.Clamp(book.Rating ?? 0, 0, 5);
        RatingOn.Text = string.Join(" ", Enumerable.Repeat("★", rating)) + (rating > 0 ? " " : "");
        RatingOff.Text = string.Join(" ", Enumerable.Repeat("★", 5 - rating));
        RatingNote.Text = book.Rating is null ? "Без оценки" : $"{rating} из 5";
        Fact[] fields = [new("Серия", book.Series), new("Номер в серии", book.SeriesNumber), new("Дата написания", book.WrittenDate), new("Возраст", book.AgeRating), new("Теги", book.Tags),
            new("Жанры", book.Genres), new("Издательство", book.Publisher), new("Год", book.Year?.ToString()),
            new("Страниц", book.Pages?.ToString()), new("ISBN", book.Isbn), new("Язык", book.Language), new("Формат", book.EditionFormat),
            new("Расположение", book.Location), new("Оригинальное название", book.OriginalTitle)];
        var facts = fields.Where(field => !string.IsNullOrWhiteSpace(field.Value)).ToArray();
        Facts.ItemsSource = facts;
        EditionSection.Visibility = Show(facts.Length > 0);
        DescriptionText.Text = book.Description;
        DescriptionSection.Visibility = Show(!string.IsNullOrWhiteSpace(book.Description));
        NotesText.Text = book.Notes;
        NotesSection.Visibility = Show(!string.IsNullOrWhiteSpace(book.Notes));
        CardShelves.Text = book.Shelves.Count == 0 ? "" : $"Полки: {string.Join(" · ", book.Shelves)}";
        CardShelves.Visibility = Show(book.Shelves.Count > 0);
        var attachments = book.Files.Select(file => new Attachment(file)).ToArray();
        Attachments.ItemsSource = attachments;
        NoAttachments.Visibility = Show(attachments.Length == 0);
        ManageAttachmentsButton.Content = attachments.Length == 0 ? "Добавить вложения…" : "Изменить вложения…";
        OpenFirstButton.Visibility = Show(attachments.Length > 0);
        OpenFirstLabel.Text = book.Files.FirstOrDefault()?.IsFolder == true ? "Открыть папку" : "Открыть файл";
        var litResUrl = LitResPage.GetBookUrl(book.LitResUrl, book.LitResId);
        OpenLitResButton.Visibility = Show(litResUrl is not null);
        OpenLitResButton.ToolTip = litResUrl?.AbsoluteUri;
        if (attachments.Any(a => !a.File.IsFolder)) _ = LoadSizesAsync(attachments, version);
        EmptyState.Visibility = Visibility.Collapsed;
        Card.Visibility = Visibility.Visible;
        Card.ScrollToTop();
        if (book.CoverPath is { } cover) _ = ShowCoverAsync(cover, version);
    }

    private async Task<bool> StillSelectedAsync(int version)
    {
        await Task.Delay(65);
        return !windowClosed && version == coverVersion;
    }

    private async Task ShowCoverAsync(string path, int version)
    {
        if (thumbnails.TryGetValue(path, out var thumb))
        {
            CardCover.Source = thumb.Value.Cover;
            CardCoverButton.Visibility = Visibility.Visible;
            CoverTitle.Visibility = Visibility.Collapsed;
        }
        if (!await StillSelectedAsync(version)) return;
        BitmapImage image;
        try { image = await Task.Run(() => Covers.Load(path)); }
        catch (Exception) { return; } // An unavailable image must not prevent opening the card.
        if (version != coverVersion) return;
        CardCover.Source = image;
        CardCoverButton.Visibility = Visibility.Visible;
        CoverTitle.Visibility = Visibility.Collapsed;
    }

    private void OpenCoverPreview(object sender, RoutedEventArgs e)
    {
        if (current is { } book && CardCover.Source is { } image)
            new CoverPreviewWindow(book.Title, image) { Owner = this }.ShowDialog();
    }

    private async Task LoadSizesAsync(Attachment[] attachments, int version)
    {
        if (!await StillSelectedAsync(version)) return;
        var loaded = await Task.Run(() => attachments.Select(a => a.File.IsFolder ? a : a with { Size = FileSize(a.File.Path) }).ToArray());
        if (version == coverVersion) Attachments.ItemsSource = loaded;
    }

    private static string FileSize(string path)
    {
        try
        {
            var size = new FileInfo(path).Length;
            return size switch { >= 1048576 => $"{size / 1048576d:0.#} МБ", >= 1024 => $"{size / 1024d:0.#} КБ", _ => $"{size} Б" };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return "—"; }
    }

    private static Visibility Show(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

    private void OpenFirst(object sender, RoutedEventArgs e) { if (current?.Files.FirstOrDefault() is { } file) OpenFile(file); }
    private void OpenLitRes(object sender, RoutedEventArgs e)
    {
        if (current is not { } book || LitResPage.GetBookUrl(book.LitResUrl, book.LitResId) is not { } url) return;
        try { using var process = Process.Start(new ProcessStartInfo(url.AbsoluteUri) { UseShellExecute = true }); }
        catch (Exception error) { ShowError(error); }
    }
    private void OpenAttachment(object sender, RoutedEventArgs e) { if (sender is FrameworkElement { DataContext: Attachment attachment }) OpenFile(attachment.File); }

    private async Task EditAsync(Book book, bool isNew = false, bool openAttachments = false, IReadOnlyList<string>? dropped = null, byte[]? embeddedCover = null)
    {
        var sources = metadataSources.Where(item => item.Toggle.IsChecked).Select(item => item.Source).ToArray();
        var editor = new BookEditor(book, catalog.Save, sources, options.BooksFolder, openAttachments, dropped, embeddedCover,
            ShelfFilter.Items.Cast<string>().Skip(1).ToArray(), isNew) { Owner = this };
        if (editor.ShowDialog() != true) return;
        await UpdateGenresAsync();
        if (isNew)
        {
            ClearFilters();
            searchTimer.Stop();
        }
        await RefreshAsync(book.Id);
    }

    private async void AddBook(object sender, RoutedEventArgs e) => await EditAsync(new Book(), true);
    private async void EditBook(object sender, RoutedEventArgs e) { if (current is { } book) await EditAsync(book); }
    private async void ManageAttachments(object sender, RoutedEventArgs e) { if (current is { } book) await EditAsync(book, openAttachments: true); }

    private bool processingDrop;

    private void FileDragOver(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        e.Effects = !batchMode && !processingDrop && (e.AllowedEffects & DragDropEffects.Copy) != 0 && DropPaths(e).Length > 0
            ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private static string[] DropPaths(DragEventArgs e) => e.Data.GetData(DataFormats.FileDrop) is string[] paths
        ? paths.Where(AttachmentFormats.IsSupported).Distinct(StringComparer.OrdinalIgnoreCase).ToArray() : [];

    private async void FileDrop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        e.Handled = true;
        e.Effects = DragDropEffects.None;
        if (batchMode || processingDrop || (e.AllowedEffects & DragDropEffects.Copy) == 0) return;
        var paths = DropPaths(e);
        if (paths.Length == 0) return;
        e.Effects = DragDropEffects.Copy;
        processingDrop = true;
        try
        {
            if (ReferenceEquals(sender, DetailsPane) && current is { } book)
                await EditAsync(book, openAttachments: true, dropped: paths);
            else
            {
                foreach (var path in paths)
                {
                    var draft = await Task.Run(() => LocalBookMetadata.Read(path));
                    if (windowClosed) break;
                    await EditAsync(draft.Book, isNew: true, dropped: [path], embeddedCover: draft.Cover);
                }
            }
        }
        catch (Exception error) { if (!windowClosed) ShowError(error); }
        finally { processingDrop = false; }
    }
    private async void BookDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ListView.IsChecked == true && e.OriginalSource is DependencyObject target && ItemsControl.ContainerFromElement(BookList, target) is ListBoxItem { DataContext: BookRow item }
            && current is { } book && book.Id == item.Id) await EditAsync(book);
    }

    private async void DeleteBook(object sender, RoutedEventArgs e)
    {
        if (current is not { } book) return;
        if (!LibraryDialog.ConfirmDelete(this, "Удаление книги", $"Удалить «{book.Title}» из каталога? Прикреплённые файлы останутся на диске.")) return;
        try { catalog.Delete(book.Id); Covers.Remove(book.CoverPath); await UpdateGenresAsync(); await RefreshAsync(); }
        catch (Exception error) { ShowError(error); }
    }

    private void OpenFile(BookFile file)
    {
        if (!(file.IsFolder ? Directory.Exists(file.Path) : File.Exists(file.Path)))
        {
            LibraryDialog.Inform(this, file.IsFolder ? "Папка не найдена" : "Файл не найден", "Если вложение перенесли, укажите новый путь в разделе «Настройки → Проверить вложения».");
            return;
        }
        try
        {
            if (!file.IsFolder && !AttachmentFormats.IsSupported(file.Path)) throw new InvalidOperationException("Формат файла не поддерживается.");
            using var process = Process.Start(new ProcessStartInfo(Path.GetFullPath(file.Path)) { UseShellExecute = true, Verb = "open" });
        }
        catch (Exception error) { ShowError(error); }
    }

    private void ShowError(Exception error) => LibraryDialog.Inform(this, "Не удалось выполнить действие", error.Message);
}

internal sealed record Fact(string Label, string? Value);
internal sealed record Attachment(BookFile File, string? Size = null)
{
    public string Format => File.IsFolder ? "ПАПКА" : Path.GetExtension(File.Name).TrimStart('.').ToUpperInvariant();
}

internal sealed record BookRow(BookListItem Item)
{
    public string? CoverPath => Item.CoverPath;
    public Guid Id => Item.Id;
    public int? Pages => Item.Pages;
    public string Title => Item.Title;
    public string Authors => Item.Authors;
    public ReadingStatus Status => Item.Status;
    public string StatusLabel => StatusChoice.LabelFor(Status);
    public string ListDetail => Item.Series.Length > 0
        ? (Item.SeriesNumber.Length > 0 ? $"№ {Item.SeriesNumber} · {Item.Series}" : Item.Series)
        : Pages is > 0 ? $"{Pages:N0} стр." : string.Empty;
    public string ShelfLabel => string.IsNullOrWhiteSpace(Authors) ? Title : $"{Title} — {Authors}";
    public string Initial => Title.Length == 0 ? "?" : StringInfo.GetNextTextElement(Title).ToUpperInvariant();

    private static readonly SolidColorBrush[] PalettePool = [
        new SolidColorBrush((Color)ColorConverter.ConvertFromString("#1F6E5C")),
        new SolidColorBrush((Color)ColorConverter.ConvertFromString("#B0752B")),
        new SolidColorBrush((Color)ColorConverter.ConvertFromString("#7A4A6E")),
        new SolidColorBrush((Color)ColorConverter.ConvertFromString("#2E5E8C")),
        new SolidColorBrush((Color)ColorConverter.ConvertFromString("#5B3A29")),
        new SolidColorBrush((Color)ColorConverter.ConvertFromString("#3E6B4F")),
        new SolidColorBrush((Color)ColorConverter.ConvertFromString("#8C3B3B")),
        new SolidColorBrush((Color)ColorConverter.ConvertFromString("#35566B")),
        new SolidColorBrush((Color)ColorConverter.ConvertFromString("#4A5F43")),
        new SolidColorBrush((Color)ColorConverter.ConvertFromString("#684273"))
    ];

    public Brush PaletteBrush
    {
        get
        {
            return PalettePool[(uint)Id.GetHashCode() % PalettePool.Length];
        }
    }
}

public sealed record StatusChoice(ReadingStatus? Value, string Label)
{
    public override string ToString() => Label;

    public static IReadOnlyList<StatusChoice> Values { get; } =
        [new(ReadingStatus.Planned, "В планах"), new(ReadingStatus.Reading, "Читаю"), new(ReadingStatus.Finished, "Прочитано")];
    public static string LabelFor(ReadingStatus value) => Values.FirstOrDefault(status => status.Value == value)?.Label ?? "Без статуса";
}
