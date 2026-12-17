using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using System.Runtime.CompilerServices;
using static System.Math;

namespace VibeBooks.App;

public sealed partial class ShelfBook
{
    // Resolve just the top of the original mesh, including the first rows of the jacket.
    sealed class HeadStrip(ShelfBook book) : FrameworkElement
    {
        const int Columns = 4, Rows = 4;
        static readonly int[] Weights = [1, 3, 5, 7, 7, 5, 3, 1];
        [ThreadStatic] static uint[]? tmp;
        public static double Cut(ShelfBook b, double height)
        {
            var scale = VisualTreeHelper.GetDpi(b).DpiScaleY;
            return Ceiling(height * .16 * scale) / scale;
        }
        static readonly ConditionalWeakTable<Brush, Texture> Maps = new();
        // WPF renders these tiles serially on the UI thread. Reuse the high-resolution scratch space.
        [ThreadStatic] static float[]? depth;
        [ThreadStatic] static uint[]? samples;
        [ThreadStatic] static uint[]? result;
        WriteableBitmap? output;
        readonly record struct Pose(string Title, Color Binding, double Depth, Size Size, int W, int H, long ImageId);
        sealed class Identity { public readonly long Id = Interlocked.Increment(ref next); }
        static long next;
        static readonly ConditionalWeakTable<ImageSource, Identity> Images = new();
        static readonly Dictionary<Pose, BitmapSource> Rest = new();
        static readonly Queue<Pose> Order = new();
        static int pixels;
        protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
        {
            base.OnDpiChanged(oldDpi, newDpi);
            InvalidateVisual();
        }

        sealed class Texture
        {
            public readonly uint[] Pixels;
            public readonly int Width, Height, StoredRows;
            public readonly int Offset;
            public Texture(Brush brush)
            {
                if (brush is SolidColorBrush solid)
                {
                    Width = Height = StoredRows = 1;
                    var c = solid.Color;
                    Pixels = [0xff000000u | (uint)c.R << 16 | (uint)c.G << 8 | c.B];
                    return;
                }
                // Only the top of a jacket and the end of the spine can reach the strip.
                // Keep UVs in full texture coordinates, store a guarded subset.
                BitmapSource bitmap;
                int firstX = 0, fullHeight = 0;
                if (brush is ImageBrush { ImageSource: BitmapSource source })
                {
                    bitmap = source;
                    // Front print needs its full width; the spine uses only its right end.
                    if (source.PixelWidth > source.PixelHeight) firstX = source.PixelWidth * 3 / 4;
                }
                else
                {
                    var visual = new DrawingVisual();
                    int width = brush == paper ? 2 : 256, height = brush == paper ? 64 : 352;

                    RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
                    using (var dc = visual.RenderOpen()) dc.DrawRectangle(brush, null, new Rect(0, 0, width, height));
                    fullHeight = height;
                    var target = new RenderTargetBitmap(width, brush == paper ? height : height / 4, 96, 96, PixelFormats.Pbgra32);
                    target.Render(visual);
                    bitmap = target;
                }
                Width = bitmap.PixelWidth;
                Height = fullHeight == 0 ? bitmap.PixelHeight : fullHeight;
                StoredRows = bitmap.PixelHeight;
                Offset = firstX;
                Pixels = new uint[(Width - firstX) * StoredRows];
                bitmap.CopyPixels(new Int32Rect(firstX, 0, Width - firstX, StoredRows), Pixels, (Width - firstX) * 4, 0);
            }
        }

        readonly record struct Vertex2(double X, double Y, double Q, double U, double V);
        protected override void OnRender(DrawingContext dc)
        {
            if (book.inspection || ActualHeight < 1 || ActualWidth < 1 || book.volume.Children.Count == 0) return;
            var dpi = VisualTreeHelper.GetDpi(this);
            int w = (int)Ceiling(ActualWidth * dpi.DpiScaleX);
            int h = (int)Round(Cut(book, ActualHeight) * dpi.DpiScaleY);
            var rect = new Rect(0, 0, w / dpi.DpiScaleX, h / dpi.DpiScaleY);
            bool resting = book.Turn == 0;
            var key = !resting ? default : new Pose(book.SpineTitle, ((SolidColorBrush)book.cloth).Color, book.halfDepth, RenderSize, w, h,
                book.Cover == null ? 0 : Images.GetValue(book.Cover, static _ => new Identity()).Id);
            if (resting && Rest.TryGetValue(key, out var cached))
            {
                dc.DrawImage(cached, rect);
                return;
            }
            int width = w * Columns, height = h * Rows + 2, size = width * height;
            if (samples == null || samples.Length < size)
            {
                depth = new float[size]; samples = new uint[size]; result = new uint[size / 16]; tmp = new uint[size / 2];
            }
            Array.Clear(depth!, 0, size);
            Array.Clear(samples, 0, size);
            var m = book.volume.Transform.Value;
            double eye = book.camera.Position.Y;
            double sx = ActualHeight * dpi.DpiScaleX * Columns * Distance / 2.22;
            double sy = ActualHeight * dpi.DpiScaleY * Rows * Distance / 2.22;
            double cx = ActualWidth * dpi.DpiScaleX * Columns * .5;
            double cy = ActualHeight * dpi.DpiScaleY * Rows * .5;
            Vertex2 Project(Point3D point, Point uv)
            {
                var p = m.Transform(point);
                double q = 1 / (Distance - p.Z);
                return new(cx + p.X * sx * q, cy - (p.Y - eye) * sy * q, q, uv.X * q, uv.Y * q);
            }
            foreach (GeometryModel3D part in book.volume.Children)
            {
                var mesh = (MeshGeometry3D)part.Geometry;
                var brush = ((DiffuseMaterial)((MaterialGroup)part.Material).Children[0]).Brush;
                Texture? tex = null;
                var points = mesh.Positions; var uv = mesh.TextureCoordinates; var normals = mesh.Normals;
                for (int k = 0; k < points.Count; k += 3)
                {
                    var a = Project(points[k], uv[k]); var b = Project(points[k + 1], uv[k + 1]); var c = Project(points[k + 2], uv[k + 2]);
                    if (Min(a.Y, Min(b.Y, c.Y)) >= height) continue;
                    var n = m.Transform(normals[k] + normals[k + 1] + normals[k + 2]);
                    if (n.LengthSquared > 0) n.Normalize();
                    double light = .53 + .227 * Max(0, n.Z - .6 * n.X + .8 * n.Y) + .185 * Max(0, n.Z - .6 * n.X - .8 * n.Y)
                        + .28 * Max(0, n.X + .3 * n.Y - .3 * n.Z);
                    tex ??= Maps.GetValue(brush, static b => new Texture(b));
                    Triangle(a, b, c, tex, (uint)Clamp(Round(light * 256), 0, 256), width, height, samples, depth!);
                }
            }
            // Separable 4x tent filter with two extra source rows at the join.
            for (int y = 0; y < height; y++)
            for (int x = 0; x < w; x++)
            {
                int start = y * width + x * 4 - 2;
                int j = 2 * (y * w + x);
                if (x > 0 && x + 1 < w && samples.AsSpan(start, 8).IndexOfAnyExcept(samples[start]) < 0)
                {
                    var solid = samples[start];
                    tmp![j] = (solid & 0xff00ff) << 3;
                    tmp[j + 1] = ((solid >> 8) & 0xff00ff) << 3;
                    continue;
                }
                uint rb = 0, ag = 0;
                for (int k = 0; k < 8; k++)
                {
                    uint pixel = samples[y * width + Clamp(x * 4 + k - 2, 0, width - 1)];
                    rb += (pixel & 0xff00ff) * (uint)Weights[k];
                    ag += ((pixel >> 8) & 0xff00ff) * (uint)Weights[k];
                }
                tmp![j] = (rb + 0x20002) >> 2 & 0x7ff07ff;
                tmp[j + 1] = (ag + 0x20002) >> 2 & 0x7ff07ff;
            }
            for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                uint rb = 0x800080, ag = 0x800080;
                for (int k = 0; k < 8; k++)
                {
                    int j = 2 * (Max(0, y * 4 + k - 2) * w + x);
                    rb += tmp![j] * (uint)Weights[k];
                    ag += tmp[j + 1] * (uint)Weights[k];
                }
                result![y * w + x] = ((rb >> 8) & 0xff00ff) | (ag & 0xff00ff00);
            }
            if (resting)
            {
                var image = BitmapSource.Create(w, h, 96, 96, PixelFormats.Pbgra32, null, result!, w * 4);
                image.Freeze();
                Rest[key] = image;
                Order.Enqueue(key);
                pixels += w * h;
                while (pixels > 4 * 1024 * 1024 || Rest.Count > 160)
                {
                    var old = Order.Dequeue();
                    pixels -= old.W * old.H;
                    Rest.Remove(old);
                }
                dc.DrawImage(image, rect);
                return;
            }
            if (output == null || output.PixelWidth != w || output.PixelHeight != h)
                output = new WriteableBitmap(w, h, 96, 96, PixelFormats.Pbgra32, null);
            output.WritePixels(new Int32Rect(0, 0, w, h), result!, w * 4, 0);
            dc.DrawImage(output, rect);
        }

        static void Triangle(Vertex2 a, Vertex2 b, Vertex2 c, Texture tex, uint light, int width, int height, uint[] color, float[] z)
        {
            if (a.Y > b.Y) (a, b) = (b, a);
            if (b.Y > c.Y) (b, c) = (c, b);
            if (a.Y > b.Y) (a, b) = (b, a);
            int y0 = Max(0, (int)Ceiling(a.Y - .5)), y1 = Min(height, (int)Ceiling(c.Y - .5));
            for (int y = y0; y < y1; y++)
            {
                var p = At(a, c, y + .5);
                var r = y + .5 < b.Y ? At(a, b, y + .5) : At(b, c, y + .5);
                if (p.X > r.X) (p, r) = (r, p);
                const double phase = .5;
                int left = Max(0, (int)Ceiling(p.X - phase)), right = Min(width, (int)Ceiling(r.X - phase));
                if (left >= right) continue;
                double inv = 1 / (r.X - p.X), t = left + phase - p.X;
                double dq = (r.Q - p.Q) * inv, du = (r.U - p.U) * inv, dv = (r.V - p.V) * inv;
                double q = p.Q + dq * t, u = p.U + du * t, v = p.V + dv * t;
                for (int i = y * width + left, end = y * width + right; i < end; i++, q += dq, u += du, v += dv)
                {
                    if (q <= z[i]) continue;
                    z[i] = (float)q;
                    uint pixel = tex.Pixels[0];
                    if (tex.Pixels.Length > 1)
                    {
                        double scale = 1 / q;
                        double x = Clamp(u * scale * tex.Width - .5, tex.Offset, tex.Width - 1);
                        double row = Clamp(v * scale * tex.Height - .5, 0, tex.StoredRows - 1);
                        int tx = (int)x, ty = (int)row;
                        int index = ty * (tex.Width - tex.Offset) + tx - tex.Offset;
                        int rightIndex = tx + 1 < tex.Width ? index + 1 : index;
                        int stride = ty + 1 < tex.StoredRows ? tex.Width - tex.Offset : 0;
                        uint fx = (uint)((x - tx) * 256), fy = (uint)((row - ty) * 256);
                        var pixels = tex.Pixels;
                        pixel = Mix(Mix(pixels[index], pixels[rightIndex], fx),
                            Mix(pixels[index + stride], pixels[rightIndex + stride], fx), fy);
                    }
                    color[i] = 0xff000000u | ((((pixel & 0xff00ff) * light) >> 8) & 0xff00ff) | ((((pixel & 0xff00) * light) >> 8) & 0xff00);
                }
            }
            static uint Mix(uint a, uint b, uint t)
            {
                uint rb = (a & 0xff00ff) * (256 - t) + (b & 0xff00ff) * t;
                uint g = (a & 0xff00) * (256 - t) + (b & 0xff00) * t;
                return ((rb >> 8) & 0xff00ff) | ((g >> 8) & 0xff00);
            }
            static Vertex2 At(Vertex2 a, Vertex2 b, double y)
            {
                double t = (y - a.Y) / (b.Y - a.Y);
                return new(a.X + (b.X - a.X) * t, y, a.Q + (b.Q - a.Q) * t, a.U + (b.U - a.U) * t, a.V + (b.V - a.V) * t);
            }
        }
    }
}
