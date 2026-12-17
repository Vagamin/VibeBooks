using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace VibeBooks.App;

public partial class MainWindow
{
    private ContentPresenter? shelfZoom;
    private ShelfBook? zoomSource;
    private ShelfBook? zoomVolume;
    private Rect zoomTarget;
    private Rect zoomOrigin;
    private bool zoomClosing;
    private IInputElement? zoomPreviousFocus;

    private void InspectShelfBook(BookRow row)
    {
        if (shelfZoom is not null) return;
        if (BookList.ItemContainerGenerator.ContainerFromItem(row) is null)
        {
            BookList.ScrollIntoView(row);
            BookList.UpdateLayout();
        }
        if (BookList.ItemContainerGenerator.ContainerFromItem(row) is not ListBoxItem container ||
            FindShelfVolume(container) is not { ActualWidth: > 0, ActualHeight: > 0 } source) return;

        ShelfZoomLayer.Visibility = Visibility.Visible;
        ShelfZoomLayer.UpdateLayout();
        zoomOrigin = source.TransformToVisual(ShelfZoomLayer).TransformBounds(new Rect(source.RenderSize));
        var (w, h) = (ShelfZoomLayer.ActualWidth, ShelfZoomLayer.ActualHeight);
        if (w <= 0 || h <= 0) { ShelfZoomLayer.Visibility = Visibility.Collapsed; return; }
        var scale = Math.Max(1, Math.Min(2.85, Math.Min((h - 38) / zoomOrigin.Height, (w - 40) / zoomOrigin.Width)));
        var x = Math.Clamp(zoomOrigin.X + zoomOrigin.Width * (1 - scale) / 2, 8, Math.Max(8, w - zoomOrigin.Width * scale - 8));
        var y = Math.Clamp(zoomOrigin.Y + zoomOrigin.Height * (1 - scale) / 2, 8, Math.Max(8, h - zoomOrigin.Height * scale - 8));
        var zoom = new ContentPresenter
        {
            Content = row, ContentTemplate = (DataTemplate)FindResource("ShelfTemplate"),
            Width = zoomOrigin.Width, Height = zoomOrigin.Height, RenderTransform = new TransformGroup { Children = { new ScaleTransform(), new TranslateTransform() } }
        };
        zoomPreviousFocus = Keyboard.FocusedElement;
        shelfZoom = zoom;
        zoomTarget = new Rect(x, y, zoomOrigin.Width * scale, zoomOrigin.Height * scale);
        inspectionBounds = zoomTarget;
        inspectionScale = 1;
        zoomSource = source;
        source.SetCurrentValue(OpacityProperty, 0d);
        Canvas.SetLeft(zoom, zoomOrigin.X);
        Canvas.SetTop(zoom, zoomOrigin.Y);
        ShelfZoomLayer.Children.Add(zoom);
        ShelfZoomLayer.Background = new SolidColorBrush(Color.FromRgb(8, 13, 15)) { Opacity = 0 };
        ShelfZoomLayer.UpdateLayout();
        if (shelfZoom != zoom) return;
        zoomVolume = FindShelfVolume(zoom);
        zoomVolume?.SetInspectionResolution(scale);
        ShelfZoomLayer.Focus();
        AnimateShelfZoom(zoom, x, y, scale);
    }

    private Point? orbitPress;
    private Point orbitLast;
    private Vector? orbitAngles;
    private Vector orbitSpeed;
    private long orbitTime;
    private double inspectionScale = 1;
    private Rect inspectionBounds;

    private void TrackShelfZoom(object sender, MouseEventArgs e)
    {
        var point = e.GetPosition(ShelfZoomLayer);
        if (orbitPress is not Point press)
        {
            if (!orbitAngles.HasValue) AimShelfZoom(point);
            return;
        }
        if (zoomVolume == null || (point - press).Length < 3 && orbitLast == press) return;
        var delta = point - orbitLast;
        var move = new Vector(delta.X * .68, delta.Y * .55);
        orbitAngles = (orbitAngles ?? zoomVolume.Orientation) + move;
        zoomVolume.Orbit(orbitAngles);
        var now = Environment.TickCount64;
        double elapsed = Math.Max(8, now - orbitTime);
        orbitSpeed = orbitSpeed * .55 + move * (450 / elapsed);
        orbitTime = now;
        orbitLast = point;
        e.Handled = true;
    }

    private void EndOrbit(object sender, MouseButtonEventArgs e)
    {
        if (!orbitPress.HasValue) return;
        orbitPress = null;
        ShelfZoomLayer.ReleaseMouseCapture();
        e.Handled = true;
        if (!SystemParameters.ClientAreaAnimation || Environment.TickCount64 - orbitTime > 80 || orbitSpeed.Length < 10) return;
        if (orbitSpeed.Length > 480) orbitSpeed *= 480 / orbitSpeed.Length;
        orbitTime = Environment.TickCount64;
        CompositionTarget.Rendering += CoastOrbit;
    }

    private void CoastOrbit(object? sender, EventArgs e)
    {
        if (zoomVolume == null || orbitAngles == null || orbitSpeed.Length < 2)
        {
            CompositionTarget.Rendering -= CoastOrbit;
            return;
        }
        long now = Environment.TickCount64;
        double dt = Math.Clamp((now - orbitTime) / 1000d, 0, .05);
        orbitTime = now;
        orbitAngles += orbitSpeed * dt;
        orbitSpeed *= Math.Exp(-6 * dt);
        zoomVolume.Orbit(orbitAngles);
    }

    private void LostOrbitCapture(object sender, MouseEventArgs e) => orbitPress = null;

    private void ResetOrbit()
    {
        CompositionTarget.Rendering -= CoastOrbit;
        orbitPress = null;
        if (ShelfZoomLayer.IsMouseCaptured) ShelfZoomLayer.ReleaseMouseCapture();
        orbitAngles = null;
        orbitSpeed = default;
        zoomVolume?.Orbit(null);
        zoomVolume?.Tilt(default);
    }

    private void SetInspectionScale(double value)
    {
        if (shelfZoom is not { } zoom) return;
        inspectionScale = Math.Clamp(value, .65, 1.8);
        double width = zoomTarget.Width * inspectionScale, height = zoomTarget.Height * inspectionScale;
        double x = Math.Clamp(zoomTarget.X + (zoomTarget.Width - width) / 2, Math.Min(0, ShelfZoomLayer.ActualWidth - width), Math.Max(0, ShelfZoomLayer.ActualWidth - width));
        double y = Math.Clamp(zoomTarget.Y + (zoomTarget.Height - height) / 2, Math.Min(0, ShelfZoomLayer.ActualHeight - height), Math.Max(0, ShelfZoomLayer.ActualHeight - height));
        inspectionBounds = new Rect(x, y, width, height);
        var group = ((TransformGroup)zoom.RenderTransform).Children;
        var scale = (ScaleTransform)group[0];
        var offset = (TranslateTransform)group[1];
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        offset.BeginAnimation(TranslateTransform.XProperty, null);
        offset.BeginAnimation(TranslateTransform.YProperty, null);
        scale.ScaleX = scale.ScaleY = width / zoomOrigin.Width;
        zoomVolume?.SetInspectionResolution(scale.ScaleX);
        offset.X = x - zoomOrigin.X;
        offset.Y = y - zoomOrigin.Y;
    }
    private void AimShelfZoom(Point pointer)
    {
        if (inspectionActive || zoomClosing || orbitAngles.HasValue || zoomVolume == null || !SystemParameters.ClientAreaAnimation) return;
        // Use the resting bounds, not the moving cover, to avoid feedback at the edges.
        var x = (pointer.X - inspectionBounds.Left) / inspectionBounds.Width - .5;
        var y = (pointer.Y - inspectionBounds.Top) / inspectionBounds.Height - .5;
        zoomVolume.Tilt(new Point(Math.Tanh(2.4 * x), Math.Tanh(2.4 * y)));
    }

    private void ResetShelfTilt(object sender, MouseEventArgs e) => zoomVolume?.Tilt(default);

    private static ShelfBook? FindShelfVolume(DependencyObject root)
    {
        if (root is ShelfBook volume) return volume;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (FindShelfVolume(VisualTreeHelper.GetChild(root, i)) is { } child) return child;
        return null;
    }

    private void DismissShelfZoom(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (zoomClosing || shelfZoom == null) return;
        var point = e.GetPosition(ShelfZoomLayer);
        if (!inspectionBounds.Contains(point)) { CloseShelfZoom(); return; }
        CompositionTarget.Rendering -= CoastOrbit;
        if (e.ClickCount >= 2)
        {
            ResetOrbit();
            SetInspectionScale(1);
            return;
        }
        orbitLast = point;
        orbitSpeed = default;
        orbitTime = Environment.TickCount64;
        if (ShelfZoomLayer.CaptureMouse()) orbitPress = point;
    }

    private void ShelfZoomWheel(object sender, MouseWheelEventArgs e)
    {
        e.Handled = true;
        if (!zoomClosing && shelfZoom != null) SetInspectionScale(inspectionScale * Math.Pow(1.1, e.Delta / 120d));
    }
    private void ShelfZoomResized(object sender, SizeChangedEventArgs e)
    {
        if (shelfZoom is not null) FinishShelfZoom();
    }

    private void CloseShelfZoom()
    {
        if (shelfZoom is not { } zoom || zoomClosing) return;
        zoomClosing = true;
        ReleaseInspection();
        ResetOrbit();
        ShelfZoomLayer.MouseMove -= TrackShelfZoom;
        ShelfZoomLayer.MouseLeave -= ResetShelfTilt;
        zoomVolume?.Tilt(default);
        AnimateShelfZoom(zoom, zoomOrigin.X, zoomOrigin.Y, 1, FinishShelfZoom);
    }

    private void FinishShelfZoom()
    {
        ReleaseInspection();
        ShelfZoomLayer.MouseMove -= TrackShelfZoom;
        ShelfZoomLayer.MouseLeave -= ResetShelfTilt;
        ResetOrbit();
        ReleaseInspection();
        zoomVolume = null;
        zoomSource?.SetCurrentValue(OpacityProperty, 1d);
        zoomSource = null;
        shelfZoom = null;
        zoomClosing = false;
        ShelfZoomLayer.Children.Clear();
        ShelfZoomLayer.Background = Brushes.Transparent;
        ShelfZoomLayer.Visibility = Visibility.Collapsed;
        if (zoomPreviousFocus is UIElement { IsVisible: true } previous) previous.Focus();
        else BookList.Focus();
        zoomPreviousFocus = null;
        SyncGpuShelf();
    }

    private void AnimateShelfZoom(ContentPresenter zoom, double x, double y, double scale, Action? complete = null)
    {
        var transforms = ((TransformGroup)zoom.RenderTransform).Children;
        var transform = (ScaleTransform)transforms[0];
        var offset = (TranslateTransform)transforms[1];
        var opening = complete is null;
        var duration = new Duration(TimeSpan.FromMilliseconds(opening ? 360 : 280));
        if (zoomSource is { } source) zoomVolume?.Fly(opening, duration, source);
        var shade = ShelfZoomLayer.Background;
        var opacity = opening ? .57 : 0;
        if (!SystemParameters.ClientAreaAnimation)
        {
            shade.Opacity = opacity;
            offset.X = x - zoomOrigin.X; offset.Y = y - zoomOrigin.Y;
            transform.ScaleX = transform.ScaleY = scale;
            if (opening) { ShelfZoomLayer.MouseMove += TrackShelfZoom; StartInspection(); }
            complete?.Invoke();
            return;
        }
        DoubleAnimation Move(double from, double to) => new(from, to, duration)
            { EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } };
        shade.BeginAnimation(Brush.OpacityProperty, Move(shade.Opacity, opacity));
        // Move the visual without arranging the Canvas on every frame.
        var left = Move(offset.X, x - zoomOrigin.X);
        left.Completed += (_, _) =>
        {
            if (!ReferenceEquals(shelfZoom, zoom)) return;
            if (!opening) complete?.Invoke();
            else if (!zoomClosing)
            {
                ShelfZoomLayer.MouseMove += TrackShelfZoom;
                ShelfZoomLayer.MouseLeave += ResetShelfTilt;
                StartInspection();
            }
        };
        offset.BeginAnimation(TranslateTransform.XProperty, left);
        offset.BeginAnimation(TranslateTransform.YProperty, Move(offset.Y, y - zoomOrigin.Y));
        transform.BeginAnimation(ScaleTransform.ScaleXProperty, Move(transform.ScaleX, scale));
        transform.BeginAnimation(ScaleTransform.ScaleYProperty, Move(transform.ScaleY, scale));
    }
}
