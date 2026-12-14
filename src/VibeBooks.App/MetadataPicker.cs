using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using VibeBooks.Core;

namespace VibeBooks.App;

internal sealed class MetadataPicker : Window
{
    private readonly IMetadataSource source;
    private readonly CancellationTokenSource lifetime = new();
    private readonly ComboBox field = new() { ItemsSource = new[] { "Название", "Автор", "ISBN" }, MinWidth = 105 };
    private readonly TextBox query = new() { MaxLength = 200, MinWidth = 150 };
    private readonly Button search = new() { Content = "Найти", IsDefault = true };
    private readonly Button apply = new() { Content = "Заполнить пустые поля", IsEnabled = false };
    private readonly ListBox list = new();
    private readonly TextBlock message = new() { Margin = new Thickness(0, 8, 0, 8) };
    private bool closed;
    public MetadataMatch? Result { get; private set; }

    public MetadataPicker(IMetadataSource source, string title, string authors, string isbn)
    {
        this.source = source;
        Title = $"Поиск книг — {source.Name}";
        Style = (Style)FindResource("LibraryWindow");
        Width = 650; Height = 520; MinWidth = 520; MinHeight = 390;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        SourceInitialized += (_, _) => MainWindow.ApplyDarkTitleBar(this);
        field.SelectedIndex = isbn.Length != 0 ? 2 : title.Length != 0 || authors.Length == 0 ? 0 : 1;
        query.Text = field.SelectedIndex switch { 2 => isbn, 1 => authors, _ => title };
        AutomationProperties.SetName(field, "Поле поиска");
        AutomationProperties.SetName(query, "Поисковый запрос");
        AutomationProperties.SetName(list, "Результаты поиска");

        var root = new DockPanel { Margin = new Thickness(24, 20, 24, 0) };
        Content = root;
        var heading = new TextBlock { Text = $"Поиск в {source.Name}", Style = (Style)FindResource("ScreenTitle"), Margin = new Thickness(0, 0, 0, 12) };
        DockPanel.SetDock(heading, Dock.Top);
        root.Children.Add(heading);
        var inputs = new DockPanel();
        var toolbar = new Border { Style = (Style)FindResource("InsetPanel"), Child = inputs };
        DockPanel.SetDock(toolbar, Dock.Top);
        root.Children.Add(toolbar);
        query.Height = 38;
        search.Height = 38;
        DockPanel.SetDock(field, Dock.Left);
        DockPanel.SetDock(search, Dock.Right);
        query.Margin = new Thickness(8, 0, 8, 0);
        inputs.Children.Add(field); inputs.Children.Add(search); inputs.Children.Add(query);
        message.Text = $"Запрос будет отправлен в {source.Name}. Заполненные поля карточки не изменятся.";
        message.Style = (Style)FindResource("SupportingText");
        DockPanel.SetDock(message, Dock.Top);
        root.Children.Add(message);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var footer = new Border { Style = (Style)FindResource("DialogFooter"), Child = actions, Margin = new Thickness(-24, 16, -24, 0) };
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        actions.Children.Add(new Button { Content = "Отмена", IsCancel = true, Margin = new Thickness(0, 0, 8, 0) });
        apply.Style = (Style)FindResource("Primary");
        actions.Children.Add(apply);
        list.BorderThickness = new Thickness(0);
        root.Children.Add(new Border { Style = (Style)FindResource("InsetPanel"), Child = list });
        search.Click += async (_, _) => await SearchAsync();
        list.SelectionChanged += (_, _) => apply.IsEnabled = list.SelectedItem is ListBoxItem;
        apply.Click += (_, _) =>
        {
            if (list.SelectedItem is not ListBoxItem { Tag: MetadataMatch match }) return;
            Result = match;
            DialogResult = true;
        };
        Loaded += (_, _) => { query.Focus(); query.SelectAll(); };
        Closed += (_, _) => { closed = true; lifetime.Cancel(); lifetime.Dispose(); };
    }

    private async Task SearchAsync()
    {
        list.Items.Clear();
        var text = query.Text.Trim();
        if (text.Length == 0) { message.Text = "Введите запрос для поиска."; return; }
        search.IsEnabled = field.IsEnabled = query.IsEnabled = false;
        message.Text = $"Поиск в {source.Name}…";
        try
        {
            var items = await source.SearchAsync((MetadataField)field.SelectedIndex, text, lifetime.Token);
            if (closed) return;
            foreach (var item in items)
            {
                var details = new[] { item.Authors, item.Publisher, item.Year?.ToString(), item.Isbn.Length == 0 ? null : $"ISBN {item.Isbn}" };
                var result = new StackPanel { Margin = new Thickness(6) };
                result.Children.Add(new TextBlock { Text = item.Title, FontWeight = FontWeights.SemiBold });
                var subtitle = string.Join(" · ", details.Where(value => !string.IsNullOrWhiteSpace(value)));
                if (subtitle.Length > 0)
                {
                    var subtitleBlock = new TextBlock { Text = subtitle, FontSize = 12, Margin = new Thickness(0, 3, 0, 0) };
                    subtitleBlock.SetResourceReference(TextBlock.ForegroundProperty, "Quiet");
                    result.Children.Add(subtitleBlock);
                }
                list.Items.Add(new ListBoxItem { Content = result, Tag = item });
            }
            message.Text = items.Count == 0 ? "Ничего не найдено. Попробуйте другой запрос." : "Выберите книгу, чтобы перенести её данные в пустые поля карточки.";
        }
        catch (ArgumentException error) { if (!closed) message.Text = error.Message; }
        catch (OperationCanceledException) { if (!closed) message.Text = "Источник не ответил вовремя. Попробуйте ещё раз."; }
        catch (Exception) { if (!closed) message.Text = $"Не удалось получить данные от {source.Name}. Проверьте подключение или попробуйте позже."; }
        finally { if (!closed) search.IsEnabled = field.IsEnabled = query.IsEnabled = true; }
    }
}
