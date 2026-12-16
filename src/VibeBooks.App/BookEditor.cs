using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using VibeBooks.Core;

namespace VibeBooks.App;

public sealed class BookEditor : Window
{
    private readonly Book book;
    private readonly Action<Book> save;
    private readonly string booksFolder;
    private readonly Dictionary<string, TextBox> fields = [];
    private readonly ComboBox status = new() { ItemsSource = StatusChoice.Values };
    private readonly ObservableCollection<BookFile> files;
    private string? coverPath;
    private byte[]? embeddedCover;
    private readonly Image coverPreview = new() { Width = 86, Height = 116, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 8) };

    public BookEditor(Book book, Action<Book> save, IReadOnlyList<IMetadataSource> sources, string booksFolder, bool openAttachments = false,
        IReadOnlyList<string>? dropped = null, byte[]? embeddedCover = null, IReadOnlyList<string>? shelves = null, bool isNew = false)
    {
        this.book = book;
        this.save = save;
        this.booksFolder = booksFolder;
        files = new(book.Files);
        foreach (var path in dropped ?? []) AddAttachment(path, isFolder: false);
        this.embeddedCover = embeddedCover;
        coverPath = book.CoverPath;
        Style = (Style)FindResource("LibraryWindow");
        isNew |= book.Title.Length == 0;
        Title = isNew ? "Добавить книгу — VibeBooks" : "Редактировать книгу — VibeBooks";
        Width = 650;
        Height = 720;
        MinWidth = 460;
        MinHeight = 410;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        SourceInitialized += (_, _) => MainWindow.ApplyDarkTitleBar(this);
        var root = new DockPanel { Margin = new Thickness(24, 16, 24, 0) };
        Content = root;
        var heading = new TextBlock { Text = isNew ? "Новая книга" : "Редактирование книги", Style = (Style)FindResource("ScreenTitle"), Margin = new Thickness(0, 0, 0, 16) };
        DockPanel.SetDock(heading, Dock.Top);
        root.Children.Add(heading);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var footer = new Border { Style = (Style)FindResource("DialogFooter"), Margin = new Thickness(-24, 12, -24, 0), Child = actions };
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        actions.Children.Add(new Button { Content = "Отмена", IsCancel = true, Margin = new Thickness(0, 0, 8, 0) });
        var saveButton = new Button { Content = "Сохранить", IsDefault = true, Style = (Style)FindResource("Primary") };
        saveButton.Click += SaveBook;
        actions.Children.Add(saveButton);

        var tabs = new TabControl();
        root.Children.Add(tabs);
        var general = NewTab(tabs, "О книге");
        AddField(general, "Название *", nameof(Book.Title), book.Title);
        AddField(general, "Авторы", nameof(Book.Authors), book.Authors);
        AddField(general, "Оригинальное название", nameof(Book.OriginalTitle), book.OriginalTitle);
        AddField(general, "Переводчики", nameof(Book.Translators), book.Translators);
        AddField(general, "Серия", nameof(Book.Series), book.Series);
        AddField(general, "Номер в серии", nameof(Book.SeriesNumber), book.SeriesNumber);
        AddField(general, "Дата написания", nameof(Book.WrittenDate), book.WrittenDate);
        AddField(general, "Возраст", nameof(Book.AgeRating), book.AgeRating);
        AddField(general, "Теги", nameof(Book.Tags), book.Tags);
        AddField(general, "Жанры", nameof(Book.Genres), book.Genres, hint: "Перечислите через запятую, например: фантастика, приключения. По жанрам можно фильтровать каталог.");
        AddField(general, "Источники книги", nameof(Book.Sources), string.Join("; ", book.Sources), hint: "Откуда у вас книга. Укажите одну или несколько меток через точку с запятой, например: Литрес; Бумажное издание. Это не источник метаданных.");
        AddField(general, "Аннотация", nameof(Book.Description), book.Description, multiline: true);
        if (sources.Count > 0)
        {
            var lookupActions = new WrapPanel { Margin = new Thickness(0, 0, 0, 4) };
            foreach (var source in sources)
            {
                var lookup = new Button { Content = $"Найти в {source.Name}", Margin = new Thickness(0, 0, 8, 4) };
                AutomationProperties.SetAutomationId(lookup, $"Lookup-{source.Id}");
                lookup.Click += (_, _) => Lookup(source);
                lookupActions.Children.Add(lookup);
            }
            general.Children.Insert(0, lookupActions);
        }
        general.Children.Add(new TextBlock { Text = "Обложка", FontWeight = FontWeights.SemiBold });
        general.Children.Add(coverPreview);
        var coverActions = new WrapPanel();
        general.Children.Add(coverActions);
        var chooseCover = new Button { Content = "Выбрать обложку", Margin = new Thickness(0, 0, 8, 4) };
        var removeCover = new Button { Content = "Убрать обложку", Margin = new Thickness(0, 0, 0, 4), IsEnabled = coverPath is not null || embeddedCover is not null };
        coverActions.Children.Add(chooseCover);
        coverActions.Children.Add(removeCover);
        chooseCover.Click += (_, _) =>
        {
            var picker = new OpenFileDialog { Filter = "Изображения (*.jpg;*.jpeg;*.png)|*.jpg;*.jpeg;*.png", CheckFileExists = true };
            if (picker.ShowDialog(this) != true) return;
            try
            {
                coverPreview.Source = Covers.Load(picker.FileName);
                coverPath = picker.FileName;
                this.embeddedCover = null;
                coverPreview.Visibility = Visibility.Visible;
                removeCover.IsEnabled = true;
            }
            catch (Exception error) { LibraryDialog.Inform(this, "Не удалось открыть обложку", error.Message); }
        };
        removeCover.Click += (_, _) =>
        {
            coverPath = null;
            this.embeddedCover = null;
            coverPreview.Source = null;
            coverPreview.Visibility = Visibility.Collapsed;
            removeCover.IsEnabled = false;
        };
        coverPreview.Visibility = Visibility.Collapsed;
        if (embeddedCover is not null)
        {
            try { coverPreview.Source = Covers.Load(embeddedCover); coverPreview.Visibility = Visibility.Visible; }
            catch (Exception) { this.embeddedCover = null; removeCover.IsEnabled = coverPath is not null; }
        }

        var edition = NewTab(tabs, "Издание");
        AddField(edition, "ISBN", nameof(Book.Isbn), book.Isbn, hint: "Номер конкретного издания: обычно указан рядом со штрихкодом или на странице с выходными данными.");
        AddField(edition, "Издательство", nameof(Book.Publisher), book.Publisher);
        AddField(edition, "Год", nameof(Book.Year), book.Year?.ToString());
        AddField(edition, "Язык", nameof(Book.Language), book.Language);
        AddField(edition, "Переплёт или формат издания", nameof(Book.EditionFormat), book.EditionFormat, hint: "Например, твёрдый переплёт или электронное издание. Файлы добавляются отдельно на вкладке «Файлы».");
        AddField(edition, "Страниц", nameof(Book.Pages), book.Pages?.ToString());

        var personal = NewTab(tabs, "Моя библиотека");
        status.SelectedItem = StatusChoice.Values.FirstOrDefault(choice => choice.Value == book.Status) ?? StatusChoice.Values[0];
        AddLabel(personal, "Статус чтения", status);
        AddField(personal, "Мои полки", nameof(Book.Shelves), string.Join("; ", book.Shelves),
            hint: "Перечислите полки через точку с запятой: На отпуск; Перечитать. Новые названия появятся в фильтре каталога.");
        if (shelves?.Count > 0)
        {
            var picker = new ComboBox { ItemsSource = shelves, Margin = new Thickness(0, 0, 0, 12) };
            AddLabel(personal, "Добавить на существующую полку", picker);
            picker.SelectionChanged += (_, _) =>
            {
                if (picker.SelectedItem is not string shelf) return;
                var input = fields[nameof(Book.Shelves)];
                input.Text = string.Join("; ", BookSources.Normalize(input.Text.Split(';').Append(shelf)));
                picker.SelectedIndex = -1;
            };
        }
        AddField(personal, "Оценка (от 1 до 5)", nameof(Book.Rating), book.Rating?.ToString());
        AddField(personal, "Расположение экземпляра", nameof(Book.Location), book.Location, hint: "Где искать ваш экземпляр, например: «Дома, полка 2» или «Одолжил Анне». Путь к электронному файлу указывать здесь не нужно.");
        AddField(personal, "Заметки", nameof(Book.Notes), book.Notes, multiline: true, hint: "Ваши личные заметки, цитаты или впечатления. Краткое описание книги можно добавить в «Аннотацию».");

        var attachments = NewTab(tabs, "Файлы");
        var attachmentHint = new TextBlock
        {
            Text = "Прикрепите электронную книгу, отдельные аудиофайлы или папку с главами. Файлы копируются в папку библиотеки, а для папки сохраняется только путь. Оригиналы остаются на месте.",
            Style = (Style)FindResource("SupportingText"),
            Margin = new Thickness(0, 0, 0, 12)
        };
        attachmentHint.SetResourceReference(TextBlock.ForegroundProperty, "Quiet");
        attachments.Children.Add(attachmentHint);
        var list = new ListBox { ItemsSource = files, DisplayMemberPath = nameof(BookFile.Path), MinHeight = 150, MaxHeight = 290 };
        AutomationProperties.SetName(list, "Прикреплённые файлы и папки");
        attachments.Children.Add(list);
        var fileActions = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        attachments.Children.Add(fileActions);
        var attach = new Button { Content = "Прикрепить файлы", Margin = new Thickness(0, 0, 8, 4) };
        attach.Click += (_, _) => AttachFiles();
        fileActions.Children.Add(attach);
        var attachFolder = new Button { Content = "Прикрепить папку", Margin = new Thickness(0, 0, 8, 4) };
        attachFolder.Click += (_, _) => AttachFolder();
        fileActions.Children.Add(attachFolder);
        var detach = new Button { Content = "Убрать из карточки", Margin = new Thickness(0, 0, 0, 4), IsEnabled = false };
        list.SelectionChanged += (_, _) => detach.IsEnabled = list.SelectedItem is BookFile;
        detach.Click += (_, _) => { if (list.SelectedItem is BookFile file) files.Remove(file); };
        fileActions.Children.Add(detach);
        if (openAttachments) tabs.SelectedIndex = tabs.Items.Count - 1;
        Loaded += (_, _) => { if (openAttachments) attach.Focus(); else fields[nameof(Book.Title)].Focus(); _ = LoadInitialCoverAsync(); };
    }

    private async Task LoadInitialCoverAsync()
    {
        if (book.CoverPath is not { } initial) return;
        try
        {
            var image = await Task.Run(() => Covers.Load(initial));
            if (coverPath != initial || !IsVisible) return;
            coverPreview.Source = image;
            coverPreview.Visibility = Visibility.Visible;
        }
        catch (Exception) { }
    }

    private void Lookup(IMetadataSource metadata)
    {
        string Read(string key) => fields[key].Text.Trim();
        var picker = new MetadataPicker(metadata, Read(nameof(Book.Title)), Read(nameof(Book.Authors)), Read(nameof(Book.Isbn))) { Owner = this };
        if (picker.ShowDialog() != true || picker.Result is not { } result) return;
        void Fill(string key, string? value)
        {
            if (Read(key).Length == 0 && !string.IsNullOrWhiteSpace(value)) fields[key].Text = value;
        }
        Fill(nameof(Book.Title), result.Title);
        Fill(nameof(Book.Authors), result.Authors);
        Fill(nameof(Book.Isbn), result.Isbn);
        Fill(nameof(Book.Publisher), result.Publisher);
        Fill(nameof(Book.Year), result.Year?.ToString());
    }

    private static StackPanel NewTab(TabControl tabs, string name)
    {
        var panel = new StackPanel { Margin = new Thickness(4, 8, 4, 8) };
        tabs.Items.Add(new TabItem { Header = name, Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } });
        return panel;
    }

    private static void AddLabel(Panel panel, string label, Control control)
    {
        panel.Children.Add(new Label { Content = label, Target = control });
        control.Margin = new Thickness(0, 0, 0, 14);
        panel.Children.Add(control);
    }

    private void AddField(Panel panel, string label, string key, string? value, bool multiline = false, string? hint = null)
    {
        var input = new TextBox { Text = value ?? "", MaxLength = multiline ? 40000 : 500 };
        if (multiline)
        {
            input.AcceptsReturn = true;
            input.TextWrapping = TextWrapping.Wrap;
            input.Height = 88;
            input.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        }
        fields.Add(key, input);
        AddLabel(panel, label, input);
        if (hint is null) return;
        input.Margin = new Thickness(0, 0, 0, 4);
        AutomationProperties.SetHelpText(input, hint);
        var description = new TextBlock { Text = hint, Style = (Style)FindResource("SupportingText"), Margin = new Thickness(0, 0, 0, 14) };
        panel.Children.Add(description);
    }

    private void AttachFiles()
    {
        var picker = new OpenFileDialog { Filter = AttachmentFormats.Filter, Multiselect = true, CheckFileExists = true };
        if (picker.ShowDialog(this) != true) return;
        foreach (var path in picker.FileNames)
            if (AttachmentFormats.IsSupported(path)) AddAttachment(path, isFolder: false);
    }

    private void AttachFolder()
    {
        var picker = new OpenFolderDialog { Title = "Выберите папку с аудиокнигой" };
        if (picker.ShowDialog(this) == true) AddAttachment(Path.TrimEndingDirectorySeparator(picker.FolderName), isFolder: true);
    }

    private void AddAttachment(string path, bool isFolder)
    {
        if (!files.Any(file => file.IsFolder == isFolder && string.Equals(file.Path, path, StringComparison.OrdinalIgnoreCase)))
            files.Add(new BookFile(Guid.NewGuid(), path) { IsFolder = isFolder });
    }

    private async void SaveBook(object sender, RoutedEventArgs e)
    {
        string Field(string key) => fields[key].Text.Trim();
        int? Number(string key, string label, int max)
        {
            var text = Field(key);
            if (text.Length == 0) return null;
            if (int.TryParse(text, out int value) && value >= 1 && value <= max) return value;
            throw new ArgumentException($"«{label}»: укажите целое число от 1 до {max} или оставьте поле пустым.");
        }

        string? newCover = null;
        var copied = new List<string>();
        var busy = true;
        void PreventClose(object? _, System.ComponentModel.CancelEventArgs args) => args.Cancel = busy;
        Closing += PreventClose;
        IsEnabled = false;
        try
        {
            if (Field(nameof(Book.Title)).Length == 0) throw new ArgumentException("Укажите название книги.");
            var changes = book with
            {
                Title = Field(nameof(Book.Title)), Authors = Field(nameof(Book.Authors)), OriginalTitle = Field(nameof(Book.OriginalTitle)),
                Tags = Field(nameof(Book.Tags)),
                AgeRating = Field(nameof(Book.AgeRating)),
                SeriesNumber = Field(nameof(Book.SeriesNumber)),
                WrittenDate = Field(nameof(Book.WrittenDate)),
                Translators = Field(nameof(Book.Translators)), Series = Field(nameof(Book.Series)), Genres = Field(nameof(Book.Genres)),
                Description = Field(nameof(Book.Description)), Isbn = Field(nameof(Book.Isbn)), Publisher = Field(nameof(Book.Publisher)),
                Language = Field(nameof(Book.Language)), Year = Number(nameof(Book.Year), "Год", 9999), Pages = Number(nameof(Book.Pages), "Страниц", int.MaxValue),
                EditionFormat = Field(nameof(Book.EditionFormat)),
                Status = (status.SelectedItem as StatusChoice)?.Value ?? ReadingStatus.Planned,
                Rating = Number(nameof(Book.Rating), "Оценка", 5), Location = Field(nameof(Book.Location)), Notes = Field(nameof(Book.Notes)), Files = files.ToArray(),
                 Sources = BookSources.Normalize(Field(nameof(Book.Sources)).Split(';')),
                 Shelves = BookSources.Normalize(Field(nameof(Book.Shelves)).Split(';'))
            };
            var chosenCover = coverPath;
            var chosenEmbedded = embeddedCover;
            await Task.Run(() =>
            {
                var existing = book.Files.Select(file => file.Id).ToHashSet();
                var attachments = changes.Files.Select(file =>
                {
                    if (file.IsFolder || existing.Contains(file.Id)) return file;
                    var folder = Path.Combine(booksFolder, file.Id.ToString("N"));
                    Directory.CreateDirectory(folder);
                    var target = Path.Combine(folder, file.Name);
                    using (var input = File.OpenRead(file.Path))
                    using (var output = new FileStream(target, FileMode.CreateNew))
                    {
                        copied.Add(target);
                        input.CopyTo(output);
                    }
                    return file with { Path = target };
                }).ToArray();
                if (chosenEmbedded is not null) newCover = Covers.Store(chosenEmbedded);
                else if (chosenCover is not null && !string.Equals(chosenCover, book.CoverPath, StringComparison.OrdinalIgnoreCase)) newCover = Covers.Store(chosenCover);
                save(changes with { CoverPath = newCover ?? chosenCover, Files = attachments });
            });
        }
        catch (Exception error)
        {
            Covers.Remove(newCover);
            foreach (var path in copied)
                try { File.Delete(path); Directory.Delete(Path.GetDirectoryName(path)!); }
                catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { }
            LibraryDialog.Inform(this, "Не удалось сохранить книгу", error.Message);
            return;
        }
        finally { busy = false; Closing -= PreventClose; IsEnabled = true; }
        if (!string.Equals(newCover ?? coverPath, book.CoverPath, StringComparison.OrdinalIgnoreCase)) Covers.Remove(book.CoverPath);
        DialogResult = true;
    }
}
