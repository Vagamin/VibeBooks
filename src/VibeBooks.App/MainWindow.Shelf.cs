using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace VibeBooks.App;

public partial class MainWindow
{
    private sealed record ShelfOptions(double Scale);
    private bool scalePending;
    private TimeSpan lastScaleFrame;
    private double visibleScale = 1;
    private double scaleVelocity;
    private string ShelfPath => Path.Combine(dataFolder, "shelf.json");
    private bool displayMode;
    private WindowState previousState;
    private WindowStyle previousStyle;
    private ResizeMode previousResize;
    private readonly List<UIElement> hiddenBars = [];

    private void InitializeShelf()
    {
        var settings = new ShelfOptions(1);
        try
        {
            if (File.Exists(ShelfPath)) settings = JsonSerializer.Deserialize<ShelfOptions>(File.ReadAllText(ShelfPath)) ?? settings;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { System.Diagnostics.Trace.WriteLine(ex); }
        ShelfScale.Value = Math.Clamp(settings.Scale, .5, 1.5);
        ShelfScale.ValueChanged += (_, _) =>
        {
            // Coalesce input events, but never wait for the pointer to stop.
            if (scalePending) return;
            scalePending = true;
            lastScaleFrame = TimeSpan.Zero;
            CompositionTarget.Rendering += RenderScale;
        };
        BookList.PreviewMouseWheel += (_, e) =>
        {
            if ((ShelfView.IsChecked != true && TileView.IsChecked != true) || Keyboard.Modifiers != ModifierKeys.Control) return;
            StepScale(Math.Sign(e.Delta));
            e.Handled = true;
        };
        Closed += (_, _) =>
        {
            CompositionTarget.Rendering -= RenderScale;
            try
            {
                var value = new ShelfOptions(ShelfScale.Value);
                File.WriteAllText(ShelfPath, JsonSerializer.Serialize(value));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { System.Diagnostics.Trace.WriteLine(ex); }
        };
    }

    private void StepScale(int direction) => ShelfScale.Value = Math.Clamp(
        Math.Round(ShelfScale.Value + direction * .05, 2), ShelfScale.Minimum, ShelfScale.Maximum);

    private void SmallerBooks(object sender, RoutedEventArgs e) => StepScale(-1);
    private void LargerBooks(object sender, RoutedEventArgs e) => StepScale(1);

    private double TargetScale => ShelfView.IsChecked == true || TileView.IsChecked == true ? ShelfScale.Value : 1;

    private void RenderScale(object? sender, EventArgs e)
    {
        var time = ((RenderingEventArgs)e).RenderingTime;
        if (time == lastScaleFrame) return;
        double elapsed = lastScaleFrame == TimeSpan.Zero ? 1d / 60 : (time - lastScaleFrame).TotalSeconds;
        lastScaleFrame = time;
        double target = TargetScale;
        if (!SystemParameters.ClientAreaAnimation || !BookList.IsVisible || Math.Abs(target - visibleScale) < .0005)
        {
            UpdateShelfScale();
            return;
        }

        // A late frame must not turn into a large jump on the next layout pass.
        double dt = Math.Clamp(elapsed, 0, .032);
        // Critically damped response: keep velocity between wheel ticks and
        // slider events, without an abrupt start or overshooting the target.
        const double frequency = 29;
        double distance = visibleScale - target;
        if (scaleVelocity * distance > 0) scaleVelocity = 0;
        double slope = scaleVelocity + frequency * distance;
        double decay = Math.Exp(-frequency * dt);
        double next = target + (distance + slope * dt) * decay;
        scaleVelocity = Math.Clamp((scaleVelocity - slope * frequency * dt) * decay, -2.4, 2.4);
        visibleScale += Math.Clamp(next - visibleScale, -2.4 * dt, 2.4 * dt);
        CommitScale(visibleScale);
    }

    private void UpdateShelfScale()
    {
        CompositionTarget.Rendering -= RenderScale;
        scalePending = false;
        scaleVelocity = 0;
        visibleScale = TargetScale;
        CommitScale(visibleScale);
    }

    private void CommitScale(double scale)
    {
        if (ShelfView.IsChecked == true || TileView.IsChecked == true)
            BookshelfPanel.SetZoom(BookList, scale);
        else
            BookList.ClearValue(BookshelfPanel.ZoomProperty);
    }
    private void ResetScale(object sender, RoutedEventArgs e) => ShelfScale.Value = 1;
    private void ShowDisplay(object sender, RoutedEventArgs e)
    {
        if (batchMode || shelfCardOpen) return;
        if (!displayMode)
        {
            ShowBookshelf();
            previousState = WindowState;
            previousStyle = WindowStyle;
            previousResize = ResizeMode;
            WindowState = WindowState.Normal;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            WindowState = WindowState.Maximized;
            foreach (UIElement element in ((Grid)CollectionArea.Parent).Children)
                if (element != CollectionArea && element.Visibility == Visibility.Visible && Grid.GetRow(element) < 2)
                    hiddenBars.Add(element);
            hiddenBars.Add(CollectionHeader);
            ShelfTools.Visibility = Visibility.Collapsed;
            foreach (var element in hiddenBars) element.SetCurrentValue(VisibilityProperty, Visibility.Collapsed);
            BookList.Focus();
        }
        else
        {
            foreach (var element in hiddenBars) element.SetCurrentValue(VisibilityProperty, Visibility.Visible);
            hiddenBars.Clear();
            ShelfTools.Visibility = Visibility.Visible;
            WindowState = WindowState.Normal;
            WindowStyle = previousStyle;
            ResizeMode = previousResize;
            WindowState = previousState;
        }
        displayMode = !displayMode;
    }
}
