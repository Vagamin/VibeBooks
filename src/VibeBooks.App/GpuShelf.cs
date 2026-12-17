using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace VibeBooks.App;

public sealed partial class ShelfBook
{
    // Use the same print area, hinge and ornamental bands as the original shelf.
    internal static BitmapSource GalleryJacket(BitmapSource cover)
    {
        var binding = Sample(cover);
        var visual = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
        using (var dc = visual.RenderOpen())
        {
            dc.PushTransform(new ScaleTransform(.9, .9));
            dc.DrawRectangle(new SolidColorBrush(binding), null, new Rect(0, 0, 720, 1000));
            DrawPrint(dc, cover, binding, false);
            dc.Pop();
        }
        var texture = new RenderTargetBitmap(648, 900, 96, 96, PixelFormats.Pbgra32);
        texture.Render(visual);
        texture.Freeze();
        return texture;
    }

    internal static float[] GalleryMesh()
    {
        var data = new List<float>();
        var meshes = Shape(180);
        for (int j = 0; j < meshes.Length; j++)
        {
            var mesh = meshes[j];
            foreach (int i in mesh.TriangleIndices)
            {
                var p = mesh.Positions[i]; var n = mesh.Normals[i]; var uv = mesh.TextureCoordinates[i];
                data.AddRange(new float[] { (float)p.X, (float)p.Y, (float)p.Z, (float)n.X, (float)n.Y, (float)n.Z, (float)uv.X, (float)uv.Y, j });
            }
        }
        return data.ToArray();
    }
}

public partial class MainWindow
{
    private WebView2? gpuShelf;
    private System.Windows.Threading.DispatcherTimer? shelfIdleTimer;

    // Keep the scene warm during quick view switches. If the user stays in
    // another view, release its textures, render targets and native WebView.
    private void ScheduleShelfRelease(bool visible)
    {
        if (visible || gpuShelf == null || shelfCardOpen || shelfZoom != null)
        {
            shelfIdleTimer?.Stop();
            return;
        }
        if (shelfIdleTimer == null)
        {
            shelfIdleTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(45) };
            shelfIdleTimer.Tick += (_, _) =>
            {
                shelfIdleTimer.Stop();
                if (gpuShelf is { Visibility: Visibility.Collapsed } && !shelfCardOpen && shelfZoom == null)
                    ReleaseGpuShelf();
            };
        }
        if (!shelfIdleTimer.IsEnabled) shelfIdleTimer.Start();
    }
    private static readonly string JacketFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VibeBooks", "ShelfCache-v1");
    private const string JacketHost = "shelf-cache.invalid";
    private bool jacketMapping;
    private readonly Dictionary<(int Revision, int Index), System.Threading.CancellationTokenSource> activeJackets = new();

    private static string? JacketFile(string path, bool audio)
    {
        var file = new FileInfo(path);
        if (!file.Exists) return null;
        var fingerprint = $"{file.FullName}|{file.Length}|{file.LastWriteTimeUtc.Ticks}|{audio}";
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(fingerprint))) + ".png";
    }

    private static void TrimJackets()
    {
        try
        {
            long total = 0;
            foreach (var file in new DirectoryInfo(JacketFolder).EnumerateFiles("*.png").OrderByDescending(f => f.LastWriteTimeUtc))
            {
                if (file.Name.Length != 68) continue;
                total += file.Length;
                if (total > 512L * 1024 * 1024) file.Delete();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { System.Diagnostics.Trace.WriteLine(ex.Message); }
    }

    private int jacketWrites;
    private async Task<string> PrepareJacket(string path, bool audio, bool retry, System.Threading.CancellationToken token)
    {
        var file = jacketMapping ? await Task.Run(() => JacketFile(path,audio),token) : null;
        string? target = file == null ? null : Path.Combine(JacketFolder,file);
        string url = $"https://{JacketHost}/{file}";
        if (!retry && target != null && File.Exists(target)) return url;
        var bitmap = await Task.Run(() => Covers.Load(path,720),token);
        token.ThrowIfCancellationRequested();
        var jacket = audio ? bitmap : ShelfBook.GalleryJacket(bitmap);
        return await Task.Run(() =>
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(jacket));
            using var stream = new MemoryStream();
            encoder.Save(stream);
            token.ThrowIfCancellationRequested();
            if (target != null)
            {
                var tmp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    using (var output = File.Create(tmp)) stream.WriteTo(output);
                    File.Move(tmp,target,true);
                    if (System.Threading.Interlocked.Increment(ref jacketWrites) % 64 == 0) TrimJackets();
                    if (!retry) return url;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { System.Diagnostics.Trace.WriteLine(ex.Message); }
                finally { try { File.Delete(tmp); } catch (Exception ex) { System.Diagnostics.Trace.WriteLine(ex.Message); } }
            }
            return "data:image/png;base64," + Convert.ToBase64String(stream.GetBuffer(),0,(int)stream.Length);
        },token);
    }
    private bool useGpuShelf = true;
    private bool gpuReady;
    private int shelfRevision;
    private Guid? savedShelfAnchor;
    private double savedShelfFraction;
    private BookRow[] gpuRows = [];
    private readonly System.Threading.SemaphoreSlim shelfIo = new(3);
    private System.Threading.CancellationTokenSource? shelfRequests;

    private void CompareShelf(object sender, RoutedEventArgs e)
    {
        if (ShelfView.IsChecked != true || batchMode || shelfCardOpen || shelfZoom != null) return;
        useGpuShelf = !useGpuShelf;
        SyncGpuShelf();
    }

    private void ReleaseGpuShelf()
    {
        shelfIdleTimer?.Stop();
        gpuRows = [];

        shelfRequests?.Cancel();
        shelfRequests?.Dispose();
        shelfRequests = null;
        gpuReady = false;
        if (gpuShelf is not {} web) return;
        gpuShelf = null;
        ((System.Windows.Controls.Grid)BookList.Parent).Children.Remove(web);
        web.Dispose();
    }

    private void GpuFallback(WebView2 web, string reason)
    {
        System.Diagnostics.Trace.WriteLine(reason);
        _ = Dispatcher.InvokeAsync(() =>
        {
            if (web != gpuShelf) return;
            GpuPreview.ToolTip = reason; System.Windows.Automation.AutomationProperties.SetHelpText(BookList, reason);
            useGpuShelf = false;
            ReleaseGpuShelf();
            SyncGpuShelf();
        });
    }

    private async void SyncGpuShelf()
    {
        if (!ready || windowClosed) return;

        GpuPreview.Visibility = Visibility.Collapsed;
        bool show = useGpuShelf && ShelfView.IsChecked == true && !batchMode && !shelfCardOpen && shelfZoom == null && BookList.Items.Count > 0;
        // Only the active scene owns the visible scrollbar.
        BookList.Opacity = show && gpuReady ? 0 : 1;
        BookList.IsHitTestVisible = !(show && gpuReady);
        if (gpuShelf != null) gpuShelf.Visibility = Show(show && gpuReady);
        ScheduleShelfRelease(show);
        if (!show) return;
        if (gpuShelf is {} current)
        {
            if (gpuReady) PublishShelf(current);
            return;
        }
        var web = new WebView2 { Visibility = Visibility.Hidden, Margin = new Thickness(16,8,0,0) };
        System.Windows.Automation.AutomationProperties.SetAutomationId(web, "ShelfRenderer");
        gpuShelf = web;
        try
        {
            // WebView2 owns a native child window. Match the background outside
            // the rounded canvas to the collection panel rather than the shelf.
            // The native WebView fills even the pixels outside the canvas clip.
            for (DependencyObject? node = BookList.Parent; node != null; node = VisualTreeHelper.GetParent(node))
            {
                var brush = node switch
                {
                    System.Windows.Controls.Border border => border.Background,
                    System.Windows.Controls.Panel panel => panel.Background,
                    System.Windows.Controls.Control control => control.Background,
                    _ => null
                };
                if (brush is not SolidColorBrush { Color.A: 255 } solid) continue;
                var c = solid.Color;
                web.DefaultBackgroundColor = System.Drawing.Color.FromArgb(c.R,c.G,c.B);
                break;
            }
            ((System.Windows.Controls.Grid)BookList.Parent).Children.Add(web);
            if (inspectionEnvironment == null || inspectionEnvironment.IsFaulted)
                inspectionEnvironment = CoreWebView2Environment.CreateAsync(null, Path.Combine(Path.GetTempPath(), "VibeBooks-Renderer"), new CoreWebView2EnvironmentOptions("--use-angle=d3d11"));
            var env = await inspectionEnvironment;
            if (gpuShelf != web) return;
            await web.EnsureCoreWebView2Async(env);
            if (gpuShelf != web) return;
            var core = web.CoreWebView2;
            jacketMapping = false;
            try
            {
                Directory.CreateDirectory(JacketFolder);
                core.SetVirtualHostNameToFolderMapping(JacketHost,JacketFolder,CoreWebView2HostResourceAccessKind.Allow);
                jacketMapping = true;
                _ = Task.Run(TrimJackets);
            }
            catch (Exception ex) { System.Diagnostics.Trace.WriteLine(ex.Message); }
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
            core.Settings.AreBrowserAcceleratorKeysEnabled = false;
            core.ProcessFailed += (_,args) => GpuFallback(web,args.ProcessFailedKind.ToString());
            core.WebMessageReceived += (_,msg) => HandleShelfMessage(web,msg.TryGetWebMessageAsString());
            var background = web.DefaultBackgroundColor;
            core.NavigateToString(ShelfScene.Value.Replace("__PANEL_RGB__", $"{background.R},{background.G},{background.B}"));
            await Task.Delay(8000);
            if (!gpuReady && gpuShelf == web) GpuFallback(web,"Shelf startup timed out");
        }
        catch (Exception ex) { GpuFallback(web,ex.Message); }
    }

    // Exercise the renderer with repeated catalog entries without writing to the library.
    private static readonly int shelfStressCount = Environment.GetEnvironmentVariable("VIBEBOOKS_SHELF_BENCH") switch
    {
        "1000" => 1000, "10000" => 10000, _ => 0
    };

    private void PublishShelf(WebView2 web)
    {
        var rows = BookList.Items.OfType<BookRow>().ToArray();
        if (shelfStressCount > 0 && rows.Length > 0)
        {
            var originals = rows;
            rows = Enumerable.Range(0, shelfStressCount).Select(i => originals[i % originals.Length]).ToArray();
        }
        if (shelfRequests != null && rows.Length == gpuRows.Length && rows.Zip(gpuRows).All(p => ReferenceEquals(p.First,p.Second)))
        {
            SendShelfScale();
            return;
        }

        shelfRequests?.Cancel();
        shelfRequests?.Dispose();
        shelfRequests = new();
        int anchor = 0;
        double fraction = 0;
        if (gpuRows.Length == 0 && savedShelfAnchor is Guid saved)
        {
            int index = Array.FindIndex(rows, r => r.Item.Id == saved);
            if (index >= 0) { anchor = index; fraction = savedShelfFraction; }
        }
        savedShelfAnchor = null;
        gpuRows = rows;
        web.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new { revision = ++shelfRevision, mesh = ShelfBook.GalleryMesh(), anchor, fraction, count = rows.Length, scale = ShelfScale.Value }));
    }

    private void SendShelfScale()
    {
        if (gpuReady && gpuShelf is { IsVisible: true } web)
            web.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new { zoom = ShelfScale.Value }));
    }

    private async void HandleShelfMessage(WebView2 web, string text)
    {
        if (web != gpuShelf) return;
        try
        {
            if (text == "ready") {
                if (Environment.GetEnvironmentVariable("VIBEBOOKS_SHELF_BENCH") == "lifecycle")
                    web.CoreWebView2.PostWebMessageAsJson("{\"lifecycle\":true}");
                if (shelfStressCount > 0)
                    web.CoreWebView2.PostWebMessageAsJson("{\"stress\":true}");
                if (Environment.GetEnvironmentVariable("VIBEBOOKS_SHELF_BENCH") == "1")
                    web.CoreWebView2.PostWebMessageAsJson("{\"benchmark\":true}");
                using var resource = typeof(MainWindow).Assembly.GetManifestResourceStream("Jewel.bin")!;
                using var geometry = new MemoryStream();
                resource.CopyTo(geometry);
                web.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new { jewelMesh = geometry.ToArray() }));
                gpuReady = true; SyncGpuShelf(); return; }
            if (text.StartsWith("status:")) { GpuPreview.ToolTip = text[7..]; System.Windows.Automation.AutomationProperties.SetHelpText(web,text[7..]); return; }
            if (text.StartsWith("error:")) { GpuFallback(web,text); return; }
            if (text == "close") { CompareShelf(this,new RoutedEventArgs()); BookList.Focus(); return; }
            if (text == "escape" && displayMode) { ShowDisplay(this,new RoutedEventArgs()); return; }
            if (text == "display") { ShowDisplay(this,new RoutedEventArgs()); return; }
            if (text == "search") { SearchBox.Focus(); SearchBox.SelectAll(); return; }
            var pair = text.Split(':');
            if (pair.Length == 4 && pair[0] == "anchor" && int.TryParse(pair[1],out int rev) && rev == shelfRevision &&
                int.TryParse(pair[2],out int at) && at >= 0 && at < gpuRows.Length && int.TryParse(pair[3],out int thousandths))
            {
                savedShelfAnchor = gpuRows[at].Item.Id;
                savedShelfFraction = Math.Clamp(thousandths,0,999)/1000d;
                return;
            }
            if (pair.Length == 2 && pair[0] == "zoom" && int.TryParse(pair[1],out int percent)) { ShelfScale.Value = Math.Clamp(percent,50,150)/100d; return; }
            if (pair.Length != 3 || !int.TryParse(pair[1],out int revision) || revision != shelfRevision || !int.TryParse(pair[2],out int i) || i < 0 || i >= gpuRows.Length) return;
            var row = gpuRows[i];
            if (pair[0] == "open")
            {
                if (!web.IsVisible || !BookList.Items.Contains(row)) return;
                BookList.ScrollIntoView(row);
                BookList.UpdateLayout();
                OpenShelfCard(row);
                return;
            }
            var key = (revision,i);
            if (pair[0] == "cancel")
            {
                if (activeJackets.Remove(key,out var obsolete)) obsolete.Cancel();
                return;
            }
            if (pair[0] is not ("cover" or "retry") || shelfRequests == null || activeJackets.ContainsKey(key)) return;
            using var request = System.Threading.CancellationTokenSource.CreateLinkedTokenSource(shelfRequests.Token);
            activeJackets[key] = request;
            var token = request.Token;
            try
            {
                string? image = null;
                bool audio = false;
                await shelfIo.WaitAsync(token);
                try
                {
                    audio = string.Equals(catalog.Get(row.Item.Id)?.EditionFormat,"Аудиокнига",StringComparison.OrdinalIgnoreCase);
                    if (row.CoverPath is string path) image = await PrepareJacket(path,audio,pair[0]=="retry",token);
                }
                catch (Exception ex) { System.Diagnostics.Trace.WriteLine(ex.Message); }
                finally { shelfIo.Release(); }
                if (!token.IsCancellationRequested && web == gpuShelf)
                    web.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new { revision,i,image,audio,title=row.Title,author=row.Authors,pages=row.Pages ?? 320,color=((SolidColorBrush)row.PaletteBrush).Color.ToString()[3..] }));
            }
            finally
            {
                if (activeJackets.TryGetValue(key,out var current) && current == request) activeJackets.Remove(key);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { GpuFallback(web,ex.Message); }
    }
    // The embedded page works in both installed and single-file editions.
    private static readonly Lazy<string> ShelfScene = new(() =>
    {
        using var stream = typeof(MainWindow).Assembly.GetManifestResourceStream("ShelfScene.html")
            ?? throw new InvalidOperationException("Missing ShelfScene.html");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    });
}
