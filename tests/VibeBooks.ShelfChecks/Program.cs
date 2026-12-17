using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Data.Sqlite;
using VibeBooks.App;
using VibeBooks.Core;
using VibeBooks.Storage;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        var output = args.Length > 0 && !args.Contains("--perf") ? Path.GetFullPath(args[0]) : null;
        if (output is not null) Directory.CreateDirectory(output);

        var temp = Path.Combine(Path.GetTempPath(), $"VibeBooks-shelf-{Guid.NewGuid():N}");
        Directory.CreateDirectory(temp);
        try
        {
            var db = Path.Combine(temp, "catalog.db");
            var catalog = new SqliteCatalog(db, temp);
            var covers = Directory.CreateDirectory(Path.Combine(temp, "covers")).FullName;
            var titles = new[]
            {
                ("Мальчик из будущего", "Владимир Поселягин", 320, "#6E5B4B"),
                ("Михаил Булгаков", "Мастер и Маргарита", 480, "#8C6A3C"),
                ("Мифы Ктулху", "Говард Лавкрафт", 512, "#203A3C"),
                ("Одиссея", "Гомер", 440, "#733B27"),
                ("Отдых в лесу", "Татьяна Филатова", 260, "#232F34"),
                ("Портрет Дориана Грея", "Оскар Уайльд", 340, "#5E4D2B"),
                ("Пикник на обочине", "Аркадий и Борис Стругацкие", 220, "#7D4A27"),
                ("Путешествия Гулливера", "Джонатан Свифт", 380, "#8B2E24"),
                ("Полевик", "Черникова Елена", 190, "#364B34"),
                ("Отличница", "Татьяна Филатова", 310, "#4A4E5A"),
                ("Паук в янтарной паутине", "Анна Найденко", 280, "#483647"),
                ("Птички на проводе", "Надежда Волгина", 330, "#314D57")
            };

            // Optional existing cover directory is read-only; the user's catalog is never opened.
            var realCovers = args.Length > 1 ? Directory.GetFiles(Path.GetFullPath(args[1]), "*.jpg") : [];
            for (var i = 0; i < 100; i++)
            {
                var (title, author, pages, color) = titles[i % titles.Length];
                string? coverPath = Path.Combine(covers, $"{i}.jpg");
                if (i % 11 == 10) coverPath = null;
                else if (realCovers.Length > 0) File.Copy(realCovers[i % realCovers.Length], coverPath);
                else SaveCover(coverPath, title, author, color, i % 11 == 4 ? 360 : 240);
                catalog.Save(new Book
                {
                    Title = title, Authors = author, Pages = pages, CoverPath = coverPath,
                    Status = (ReadingStatus)(i % 3)
                });
            }

            var app = new App();
            app.InitializeComponent();
            app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));

            foreach (var theme in new[] { "Dark", "Light" })
            {
                File.WriteAllText(Path.Combine(temp, "settings.json"), $"{{\"theme\":\"{theme.ToLowerInvariant()}\"}}");
                var window = new MainWindow(catalog, Array.Empty<IMetadataSource>(), temp, autoCheckUpdates: false);
                // The injected pointer coordinates below target the WPF fallback, not the native WebView.
                typeof(MainWindow).GetField("useGpuShelf", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(window, false);
                window.Width = 1180;
                window.Height = 720;
                window.Show();
                Pump(window);

                // Switch to shelf view via the toolbar button.
                var shelfButton = Descendants(window).OfType<RadioButton>().Single(b => b.Name == "ShelfView");
                shelfButton.IsChecked = true;
                Pump(window);

                var list = Descendants(window).OfType<ListBox>().Single(l => l.Name == "BookList");
                var panel = Descendants(list).OfType<BookshelfPanel>().Single();
                Check(panel.Columns >= 5, "shelf column count");
                CheckPlacement(list, panel);

                if (output is not null)
                {
                    Capture(window, Path.Combine(output, $"shelf-{theme.ToLowerInvariant()}.png"));
                }

                // Exercise the real zoom layer independently of the desktop cursor position.
                void WaitForMotion()
                {
                    var frame = new DispatcherFrame();
                    var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(530), DispatcherPriority.Background,
                        (_, _) => frame.Continue = false, Dispatcher.CurrentDispatcher);
                    Dispatcher.PushFrame(frame);
                    timer.Stop();
                }
                var zoomBytes = GC.GetTotalAllocatedBytes(true);
                var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                void Call(string method, params object[] args) => typeof(MainWindow).GetMethod(method, flags)!.Invoke(window, args);
                var layer = (Canvas)window.FindName("ShelfZoomLayer");
                var source = Descendants(list).OfType<ShelfBook>().First(v => ReferenceEquals(v.DataContext, list.Items[2]));
                if (args.Contains("--perf") && theme == "Dark")
                {
                    using var process = System.Diagnostics.Process.GetCurrentProcess();
                    Console.WriteLine($"WPF tier {RenderCapability.Tier >> 16}, CPUs {Environment.ProcessorCount}, DPI {VisualTreeHelper.GetDpi(window).PixelsPerInchX}");
                    void Profile(string name, Action<int>? step)
                    {
                        int ticks = 0;
                        var frame = new DispatcherFrame();
                        var pulse = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
                        var watch = new System.Diagnostics.Stopwatch();
                        pulse.Tick += (_, _) =>
                        {
                            if (watch.ElapsedMilliseconds >= 2500) frame.Continue = false;
                            else step?.Invoke(ticks++);
                        };
                        var bytes = GC.GetTotalAllocatedBytes(true);
                        var cpu = process.TotalProcessorTime;
                        watch.Start();
                        pulse.Start();
                        Dispatcher.PushFrame(frame);
                        pulse.Stop();
                        process.Refresh();
                        double load = (process.TotalProcessorTime - cpu).TotalMilliseconds * 100 / watch.Elapsed.TotalMilliseconds / Environment.ProcessorCount;
                        Console.WriteLine($"PERF {name} CPU%={load:F2} WS_MiB={process.WorkingSet64 / 1048576d:F1} private_MiB={process.PrivateMemorySize64 / 1048576d:F1} alloc_MiB={(GC.GetTotalAllocatedBytes(true) - bytes) / 1048576d:F1} ticks={ticks}");
                    }
                    WaitForMotion();
                    Profile("idle", null);
                    Profile("hover", i => { if (i % 14 == 0) source.IsEngaged = !source.IsEngaged; });
                    source.IsEngaged = false;
                    WaitForMotion();
                    Call("InspectShelfBook", list.Items[2]);
                    layer.IsHitTestVisible = false;
                    WaitForMotion();
                    Profile("tilt", i => Call("AimShelfZoom", new Point(layer.ActualWidth * (.5 + .46 * Math.Sin(i * .08)), layer.ActualHeight * (.5 + .46 * Math.Cos(i * .08)))));
                    layer.ClearValue(UIElement.IsHitTestVisibleProperty);
                    Call("CloseShelfZoom");
                    WaitForMotion();
                    Profile("scroll", i => panel.SetVerticalOffset((1 - Math.Cos(i * .065)) * (panel.ExtentHeight - panel.ViewportHeight) * .5));
                    panel.SetVerticalOffset(0);
                    WaitForMotion();
                    window.Close();
                    break;
                }
                Call("InspectShelfBook", list.Items[2]);
                WaitForMotion();
                Check(layer.IsVisible && source.Opacity == 0, "zoom replaces source");
                var volume = Descendants(layer).OfType<ShelfBook>().Single();
                Check(!Descendants(volume).Any(v => v.GetType().Name == "HeadStrip"),
                    "zoom does not retain the shelf thumbnail strip");
                // Keep desktop pointer events from overwriting the injected test positions.
                layer.IsHitTestVisible = false;
                WaitForMotion();
                Call("AimShelfZoom", new Point(0, 0));
                WaitForMotion();
                CheckRigidBook(volume);
                var leftPose = (volume.ViewingYaw, volume.ViewingPitch);
                if (output != null) Capture(window, Path.Combine(output, $"zoom-{theme}.png"));
                Call("AimShelfZoom", new Point(layer.ActualWidth, layer.ActualHeight));
                WaitForMotion();
                CheckRigidBook(volume);
                var rightPose = (volume.ViewingYaw, volume.ViewingPitch);
                Console.WriteLine($"{theme}: tilt {leftPose} -> {rightPose}");
                if (SystemParameters.ClientAreaAnimation)
                    Check(leftPose.ViewingYaw > rightPose.ViewingYaw && leftPose.ViewingPitch > rightPose.ViewingPitch, "mouse controls both axes");
                var meshView = Descendants(volume).OfType<System.Windows.Controls.Viewport3D>().Single();
                var rotate = typeof(ShelfBook).GetMethod("Orbit", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
                foreach (double factor in new[] { .65, 1.8, 1.0 })
                {
                    Call("SetInspectionScale", factor);
                    foreach (double angle in new[] { 3d, 89d, 179d, 271d, 359d })
                    {
                        rotate.Invoke(volume, new object?[] { new Vector(angle, angle * .3) });
                        Pump(window);
                        Check(meshView.Clip == null, "free rotation has no front-only clipping");
                        Check(meshView.CacheMode is BitmapCache { RenderAtScale: > 1 }, "supersampling active during rotation");
                        Check(Descendants(volume).OfType<System.Windows.Controls.Grid>().Any(g => g.Effect is System.Windows.Media.Effects.ShaderEffect), "inspection filter active");
                    }
                }
                rotate.Invoke(volume, new object?[] { null });
                Console.WriteLine($"PASS {theme}: inspection filter, supersampling and free rotation at three zoom levels");
                if (output != null)
                {
                    Call("AimShelfZoom", new Point(0, layer.ActualHeight));
                    WaitForMotion();
                    Capture(window, Path.Combine(output, $"underside-{theme}.png"));
                    // Compare the same binding at both tilt limits, without changing the catalog.
                    foreach (var pages in new[] { 180, 650 })
                    {
                        volume.BookId = Guid.Empty;
                        volume.Pages = pages;
                        foreach (var right in new[] { false, true })
                        {
                            Call("AimShelfZoom", right ? new Point(layer.ActualWidth, layer.ActualHeight) : new Point(0, 0));
                            WaitForMotion();
                            var bounds = volume.TransformToAncestor(window).TransformBounds(new Rect(volume.RenderSize));
                            var top = new Rect(bounds.Left, bounds.Top, bounds.Width, Math.Min(82, bounds.Height));
                            top.Intersect(new Rect(window.RenderSize));
                            var image = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                            image.Render(window);
                            var crop = new CroppedBitmap(image, new Int32Rect((int)top.X, (int)top.Y, (int)top.Width, (int)top.Height));
                            var png = new PngBitmapEncoder();
                            png.Frames.Add(BitmapFrame.Create(crop));
                            using var file = File.Create(Path.Combine(output, $"joint-{theme}-{pages}-{right}.png"));
                            png.Save(file);
                            var spine = new CroppedBitmap(image, new Int32Rect((int)top.X, (int)top.Y, Math.Min(100, (int)top.Width), (int)(Math.Min(bounds.Bottom, image.PixelHeight) - top.Y)));
                            var titlePng = new PngBitmapEncoder();
                            titlePng.Frames.Add(BitmapFrame.Create(spine));
                            using var titleFile = File.Create(Path.Combine(output, $"spine-{theme}-{pages}-{right}.png"));
                            titlePng.Save(titleFile);
                        }
                    }
                }
                layer.ClearValue(UIElement.IsHitTestVisibleProperty);
                Call("CloseShelfZoom");
                WaitForMotion();
                Check(!layer.IsVisible && source.Opacity == 1 && layer.Children.Count == 0, "zoom restores source");
                Call("InspectShelfBook", list.Items[2]);
                layer.ClearValue(UIElement.IsHitTestVisibleProperty);
                Call("CloseShelfZoom");
                layer.ClearValue(UIElement.IsHitTestVisibleProperty);
                Call("CloseShelfZoom");
                WaitForMotion();
                Check(!layer.IsVisible && source.Opacity == 1, "interrupted zoom restores source");
                Call("InspectShelfBook", list.Items[2]);
                window.Width -= 4;
                Pump(window);
                WaitForMotion();
                Check(!layer.IsVisible && source.Opacity == 1, "resize clears zoom");
                Console.WriteLine($"PASS {theme}: zoom, two-axis tilt, immediate dismissal, resize while zoomed");

                Console.WriteLine($"{theme} zoom scenario allocated {(GC.GetTotalAllocatedBytes(true) - zoomBytes) / 1048576d:F1} MiB");
                // Reverse direction before pending decodes have a chance to finish.
                var allocated = GC.GetTotalAllocatedBytes(true);
                var timer = System.Diagnostics.Stopwatch.StartNew();
                for (var pass = 0; pass < 24; pass++)
                {
                    panel.SetVerticalOffset(pass % 2 == 0 ? double.MaxValue : 0);
                    Pump(window);
                }
                Console.WriteLine($"{theme}: 24 scroll reversals with layout: {timer.ElapsedMilliseconds} ms, allocated {(GC.GetTotalAllocatedBytes(true) - allocated) / 1048576d:F1} MiB");
                WaitForMotion();
                CheckPlacement(list, panel);
                Check(Descendants(list).OfType<ShelfBook>().Any(book => book.Cover != null), "covers return after rapid scrolling");
                // Verify scrolling keeps volumes on the wooden board.
                panel.SetVerticalOffset(180);
                Pump(window);
                CheckPlacement(list, panel);

                Check(Descendants(list).OfType<ShelfBook>().Count() < 50, "virtualization keeps offscreen books unrealized");
                if (output is not null) Capture(window, Path.Combine(output, $"shelf-{theme.ToLowerInvariant()}-scrolled.png"));
                var columns = panel.Columns;
                window.Width = 820;
                Pump(window);
                Check(panel.Columns < columns, "resizing reflows the shelf");
                CheckPlacement(list, panel);
                if (output is not null) Capture(window, Path.Combine(output, $"shelf-{theme.ToLowerInvariant()}-narrow.png"));
                panel.SetVerticalOffset(double.MaxValue);
                Pump(window);
                CheckPlacement(list, panel);
                Check(panel.VerticalOffset <= panel.ExtentHeight - panel.ViewportHeight + .1, "offset clamped at last row");
                window.Width = 1180;
                foreach (var mode in new[] { "ListView", "TileView" })
                {
                    Descendants(window).OfType<RadioButton>().Single(b => b.Name == mode).IsChecked = true;
                    Pump(window);
                    list.SelectedIndex = 0;
                    list.ScrollIntoView(list.SelectedItem);
                    WaitForMotion();
                    Check(Descendants(list).OfType<Image>().Any(image => image.IsVisible && image.Source != null &&
                        RenderOptions.GetBitmapScalingMode(image) == BitmapScalingMode.HighQuality), mode + " filtered covers");
                    if (output != null) Capture(window, Path.Combine(output, $"{mode}-{theme}.png"));
                }
                list.SelectedIndex = -1;
                shelfButton.IsChecked = true;
                Pump(window);
                panel = Descendants(list).OfType<BookshelfPanel>().Single();
                list.ItemsSource = Array.Empty<object>();
                Pump(window);
                Check(panel.ExtentHeight == 0 && !Descendants(list).OfType<ShelfBook>().Any(), "empty shelf clears books and boards");

                window.Close();
                Pump(window);
                Console.WriteLine($"PASS {theme}: real templates, baseline, hover, scroll, resize, virtualization, last row, empty collection");
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(temp, recursive: true);
        }
    }

    private static void SaveCover(string path, string title, string author, string hex, int width)
    {
        var drawing = new DrawingVisual();
        using (var dc = drawing.RenderOpen())
        {
            var baseColor = (Color)ColorConverter.ConvertFromString(hex);
            dc.DrawRectangle(new SolidColorBrush(baseColor), null, new Rect(0, 0, 240, 360));
            dc.DrawRectangle(new LinearGradientBrush(Color.FromArgb(50, 255, 255, 255), Color.FromArgb(0, 0, 0, 0), 45), null, new Rect(0, 0, 240, 360));
            dc.DrawRectangle(new LinearGradientBrush(Color.FromArgb(0, 0, 0, 0), Color.FromArgb(100, 0, 0, 0), 90), null, new Rect(0, 180, 240, 180));
            dc.DrawRectangle(null, new Pen(new SolidColorBrush(Color.FromArgb(80, 255, 255, 255)), 1.5), new Rect(14, 14, 212, 332));

            var titleText = new FormattedText(title, System.Globalization.CultureInfo.GetCultureInfo("ru-RU"), FlowDirection.LeftToRight,
                new Typeface(new FontFamily("Georgia"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal), 20, Brushes.White, 1)
            {
                MaxTextWidth = 200, TextAlignment = TextAlignment.Center
            };
            dc.DrawText(titleText, new Point(20, 80));

            var authorText = new FormattedText(author, System.Globalization.CultureInfo.GetCultureInfo("ru-RU"), FlowDirection.LeftToRight,
                new Typeface(new FontFamily("Georgia"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), 14, new SolidColorBrush(Color.FromArgb(220, 255, 255, 255)), 1)
            {
                MaxTextWidth = 200, TextAlignment = TextAlignment.Center
            };
            dc.DrawText(authorText, new Point(20, 250));
        }
        var bitmap = new RenderTargetBitmap(width, 360, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(drawing);
        var encoder = new JpegBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    private static void CheckPlacement(ListBox list, BookshelfPanel panel)
    {
        var volumes = Descendants(list).OfType<ShelfBook>().ToArray();
        Check(volumes.Length > 0, "shelf realizes visible books");
        foreach (var volume in volumes)
        {
            Check(Descendants(volume).OfType<Viewport3D>().Any(v => v.Children.Count > 0), "3D viewport populated");
            CheckRigidBook(volume);
            var cover = volume.Child!;
            var bounds = cover.TransformToAncestor(panel).TransformBounds(new Rect(cover.RenderSize));
            var row = Math.Round((bounds.Bottom + panel.VerticalOffset + BookshelfPanel.BookMargin.Bottom) / BookshelfPanel.ShelfHeight) - 1;
            var expected = (row + 1) * BookshelfPanel.ShelfHeight - panel.VerticalOffset - BookshelfPanel.BookMargin.Bottom;
            Check(Math.Abs(bounds.Bottom - expected) < 2.0, $"book baseline on board: {bounds.Bottom:F2} vs {expected:F2}");
        }
        var first = volumes[0];
        var child = first.Child!;
        var before = child.TransformToAncestor(panel).TransformBounds(new Rect(child.RenderSize));
        first.IsEngaged = true;
        // Check the final animation value, not merely its first frame.
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(330), DispatcherPriority.Background, (_, _) => frame.Continue = false, Dispatcher.CurrentDispatcher);
        Dispatcher.PushFrame(frame);
        timer.Stop();
        var after = child.TransformToAncestor(panel).TransformBounds(new Rect(child.RenderSize));
        Check(Math.Abs(after.Bottom - before.Bottom) < 3.5, "hover keeps foot near board");
        first.IsEngaged = false;
    }

    private static void CheckRigidBook(ShelfBook book)
    {
        var view = Descendants(book).OfType<Viewport3D>().Single();
        var scene = (System.Windows.Media.Media3D.Model3DGroup)((System.Windows.Media.Media3D.ModelVisual3D)view.Children[0]).Content;
        var model = scene.Children.OfType<System.Windows.Media.Media3D.Model3DGroup>().Single();
        var m = model.Transform.Value;
        var axes = new System.Windows.Media.Media3D.Vector3D[]
        {
            new(m.M11, m.M12, m.M13), new(m.M21, m.M22, m.M23), new(m.M31, m.M32, m.M33)
        };
        Check(axes.All(axis => Math.Abs(axis.LengthSquared - 1) < 1e-8) && Math.Abs(m.Determinant - 1) < 1e-8,
            "rotation preserves lengths and right angles");
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }

    private static void Pump(UIElement root)
    {
        root.UpdateLayout();
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
        root.UpdateLayout();
    }

    private static void Capture(FrameworkElement element, string path)
    {
        element.UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)element.ActualWidth, (int)element.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(element);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    private static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException(name);
    }
}
