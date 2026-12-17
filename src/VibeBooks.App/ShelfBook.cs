using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;

namespace VibeBooks.App;

using System.IO;
using System.Windows.Media.Media3D;
using static System.Math;

public sealed partial class ShelfBook : Decorator
{
    readonly AxisAngleRotation3D yaw = new(new(0, 1, 0), 29), pitch = new(new(1, 0, 0), 14);
    readonly Model3DGroup volume = new();
    readonly EdgeOverlay edges;
    readonly HeadStrip head;
    readonly BitmapCache restingCache = new(3);
    BitmapCache? inspectionCache;
    private double inspectionResolution = 6;

    internal void SetInspectionResolution(double displayScale)
    {
        // Use discrete levels to avoid reallocating a render target on every wheel tick.
        // Keep the long edge within a 2048-pixel texture on high-DPI displays.
        var dpi = VisualTreeHelper.GetDpi(this);
        double edge = Max(ActualWidth * dpi.DpiScaleX, ActualHeight * dpi.DpiScaleY);
        if (edge <= 0) return;
        double requested = displayScale <= 3 ? 6 : displayScale <= 4 ? 8 : 10;
        inspectionResolution = Min(requested, 2048d / edge);
        if (inspectionCache != null && Abs(inspectionCache.RenderAtScale - inspectionResolution) > .001)
            inspectionCache.RenderAtScale = inspectionResolution;
    }
    sealed class InspectionFilter : System.Windows.Media.Effects.ShaderEffect
    {
        static readonly DependencyProperty InputProperty = RegisterPixelShaderSamplerProperty(
            "Input", typeof(InspectionFilter), 0, System.Windows.Media.Effects.SamplingMode.Bilinear);
        public static readonly InspectionFilter Shared = Create();
        static InspectionFilter Create()
        {
            var filter = new InspectionFilter();
            filter.Freeze();
            return filter;
        }
        InspectionFilter()
        {
            PixelShader = new System.Windows.Media.Effects.PixelShader
            {
                UriSource = new Uri("pack://application:,,,/VibeBooks.App;component/Assets/Inspection.ps")
            };
            DdxUvDdyUvRegisterIndex = 0;
            UpdateShaderValue(InputProperty);
        }
    }
    Viewport3D? viewport;
    const double Distance = 12;
    readonly PerspectiveCamera camera = new(new(0, 0, Distance), new(0, 0, -1), new(0, 1, 0), 8)
    { NearPlaneDistance = Distance - 2, FarPlaneDistance = Distance + 2 };
    static readonly Brush paper = Paper();
    Brush cloth = Brushes.DarkSlateGray;
    bool dirty = true, initialized;
    Color? inspectionColor;
    static readonly SpecularMaterial Highlight = MakeHighlight();
    static SpecularMaterial MakeHighlight()
    {
        var material = new SpecularMaterial(new SolidColorBrush(Color.FromRgb(19, 19, 19)), 28);
        material.Freeze();
        return material;
    }
    double halfDepth;
    public double ViewingYaw => yaw.Angle;
    public double ViewingPitch => pitch.Angle;
    public ShelfBook()
    {
        head = new HeadStrip(this) { IsHitTestVisible = false };
        edges = new EdgeOverlay(this) { IsHitTestVisible = false };
        volume.Transform = new Transform3DGroup { Children = { new RotateTransform3D(yaw), new RotateTransform3D(pitch) } };
    }
    void Changed() { dirty = true; InvalidateArrange(); }
    public static readonly DependencyProperty CoverProperty = DependencyProperty.Register(nameof(Cover), typeof(ImageSource),
        typeof(ShelfBook), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender,
            (d, _) => ((ShelfBook)d).Changed()));
    public ImageSource? Cover { get => (ImageSource?)GetValue(CoverProperty); set => SetValue(CoverProperty, value); }

    public static readonly DependencyProperty BindingBrushProperty = DependencyProperty.Register(nameof(BindingBrush), typeof(Brush),
        typeof(ShelfBook), new FrameworkPropertyMetadata(Brushes.DarkSlateGray, FrameworkPropertyMetadataOptions.AffectsRender,
            (d, _) => ((ShelfBook)d).Changed()));
    public Brush BindingBrush { get => (Brush)GetValue(BindingBrushProperty); set => SetValue(BindingBrushProperty, value); }

    public static readonly DependencyProperty BookIdProperty = DependencyProperty.Register(nameof(BookId), typeof(Guid), typeof(ShelfBook),
        new FrameworkPropertyMetadata(Guid.Empty, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));
    public Guid BookId { get => (Guid)GetValue(BookIdProperty); set => SetValue(BookIdProperty, value); }

    public static readonly DependencyProperty PagesProperty = DependencyProperty.Register(nameof(Pages), typeof(int?), typeof(ShelfBook),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, (d, _) => ((ShelfBook)d).Changed()));
    public int? Pages { get => (int?)GetValue(PagesProperty); set => SetValue(PagesProperty, value); }

    private static readonly DependencyProperty TurnProperty = DependencyProperty.Register("Turn", typeof(double), typeof(ShelfBook),
        new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender, (d, _) => ((ShelfBook)d).UpdateJacket()));
    private double Turn => (double)GetValue(TurnProperty);

    public static readonly DependencyProperty IsEngagedProperty = DependencyProperty.Register(nameof(IsEngaged), typeof(bool), typeof(ShelfBook),
        new PropertyMetadata(false, (d, e) => ((ShelfBook)d).AnimateTurn((bool)e.NewValue ? 1 : 0)));
    public bool IsEngaged { get => (bool)GetValue(IsEngagedProperty); set => SetValue(IsEngagedProperty, value); }

    public static readonly DependencyProperty SpineTitleProperty = DependencyProperty.Register(nameof(SpineTitle), typeof(string), typeof(ShelfBook),
        new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsRender, (d, _) => ((ShelfBook)d).Changed()));
    public string SpineTitle { get => (string)GetValue(SpineTitleProperty); set => SetValue(SpineTitleProperty, value); }

    protected override Size MeasureOverride(Size limit)
    {
        var height = Min(189, Min(limit.Height, limit.Width * 1.33));
        var size = new Size(height / 1.33, height);
        Child?.Measure(size); return size;
    }
    protected override Size ArrangeOverride(Size size)
    {
        if (Child is Grid grid && grid.Children[1] is Viewport3D view)
        {
            if (!initialized)
            {
                initialized = true; view.Camera = camera;
                viewport = view;
                RenderOptions.SetBitmapScalingMode(view, BitmapScalingMode.HighQuality);
                if (!inspection) grid.Children.Add(head);
                grid.Children.Add(edges);
                view.Children.Add(new ModelVisual3D { Content = new Model3DGroup { Children = { new AmbientLight(Color.FromRgb(135, 135, 138)), new DirectionalLight(Color.FromRgb(82, 80, 78), new(.6, -.8, -1)), new DirectionalLight(Color.FromRgb(67, 66, 64), new(.6, .8, -1)), new DirectionalLight(Color.FromRgb(78, 78, 80), new(-1, -.3, .3)), volume } } });
            }
            camera.FieldOfView = 360 / PI * Atan(1.11 * Max(1, size.Width) / (Distance * Max(1, size.Height)));
            if (dirty) { Prepare(); dirty = false; }
            UpdateJacket();
            if (!IsArrangeValid) UpdateLowerClip(size);
        }
        Child?.Arrange(new Rect(size)); return size;
    }
    private Vector? orbit;
    internal Vector Orientation => new(yaw.Angle, pitch.Angle);
    internal void Orbit(Vector? rotation)
    {
        orbit = rotation;
        UpdateJacket();
    }

    void UpdateJacket()
    {
        // Only rotate the rigid model. Keep the lens fixed throughout the gesture.
        var shelfTurn = Turn * (1 - Lift);
        yaw.Angle = 23 - 8 * Turn - 12 * shelfTurn - (7 + 48 * Angle.X) * Lift;
        // Keep the top page block visible throughout hover. Blend back to the
        // inspection camera as the book leaves the shelf.
        pitch.Angle = 15 - 1.5 * shelfTurn - 8 * Lift - 19 * Pitch - 12 * Pow(Max(0, Pitch), 2);
        if (inspection && orbit is Vector rotation)
        {
            yaw.Angle = rotation.X;
            pitch.Angle = rotation.Y;
        }
        double offset = 0;
        if (Lift < 1)
        {
            // Pin the lowest projected corner to the board. At depth z the
            // bottom of the frustum is 1.11 * (1 - z / Distance) below the eye.
            var m = volume.Transform.Value;
            offset = 1.11 - .7338 * Abs(m.M12 - 1.11 * m.M13 / Distance)
                - Abs(m.M22 - 1.11 * m.M23 / Distance)
                - halfDepth * Abs(m.M32 - 1.11 * m.M33 / Distance);
        }
        camera.Position = new Point3D(0, offset * (1 - Lift), Distance);
        if (viewport != null)
        {
            // Keep a supersampled silhouette at both the opening and wheel zoom levels.
            // Cache only the active enlarged mesh above its destination resolution.
            // Apply to the parent, so the filter sees the final display pixels.
            if (inspection && Child is Grid { Effect: null } layer)
                layer.Effect = InspectionFilter.Shared;
            var cache = inspection ? inspectionCache ??= new BitmapCache(inspectionResolution) : restingCache;
            if (viewport.CacheMode != cache) viewport.CacheMode = cache;
        }
        if (IsArrangeValid) UpdateLowerClip(RenderSize);
        if (!inspection) head.InvalidateVisual();
        // Keep the antialiased silhouette active through the entire orbit.
        edges.InvalidateVisual();
    }

    // Trim the jagged last pixel of the front board with an antialiased silhouette.
    // Clip only the viewport: the contact shadow must remain on the wooden board.
    private void UpdateLowerClip(Size size)
    {
        if (viewport == null) return;
        var m = volume.Transform.Value;
        if (inspection && orbit.HasValue)
        {
            viewport.Clip = null;
            return;
        }
        var eye = camera.Position;
        double facing = eye.Y * m.M22 + Distance * m.M23 + 1;
        if (size.IsEmpty || size.Height <= 0 || facing <= 0)
        {
            viewport.Clip = null; // The underside is visible.
            return;
        }
        double depth = Round(halfDepth * 1000) / 1000;
        double inset = .8 * Min(1, facing * 2) / (VisualTreeHelper.GetDpi(this).DpiScaleY * (1 + 1.85 * Lift));
        Point Bottom(double x)
        {
            var p = m.Transform(new Point3D(x, -1, depth));
            var k = size.Height / 2.22 * Distance / (Distance - p.Z);
            return new Point(size.Width / 2 + p.X * k, size.Height / 2 - (p.Y - eye.Y) * k - inset);
        }
        var left = Bottom(-.7209);
        var right = Bottom(.7334);
        var clip = new StreamGeometry();
        using (var path = clip.Open())
        {
            // Underpaint the separately antialiased head strip so fractional zoom cannot expose the shelf at the seam.
            double top = inspection ? -size.Height : HeadStrip.Cut(this, size.Height) - 2.0;
            path.BeginFigure(new Point(-size.Width, top), true, true);
            path.LineTo(new Point(2 * size.Width, top), false, false);
            path.LineTo(new Point(2 * size.Width, right.Y), false, false);
            path.LineTo(right, false, false);
            path.LineTo(left, false, false);
            path.LineTo(new Point(-size.Width, left.Y), false, false);
        }
        clip.Freeze();
        viewport.Clip = clip;
    }

    // Antialias the long grazing edges with subpixel vector strokes. Project with
    // the same camera and pose as the mesh, without rasterizing the whole shelf.
    sealed class EdgeOverlay(ShelfBook book) : FrameworkElement
    {
        Pen? rim;
        double strokeWidth;
        private void DrawOrbitEdges(DrawingContext dc)
        {
            // Select only the external outline: adjacent faces must disagree
            // on visibility. A front-only contour would bleed through the back.
            if (ActualHeight <= 0 || ActualWidth <= 0) return;
            var matrix = book.volume.Transform.Value;
            var eye = book.camera.Position;
            var inverse = matrix;
            if (!inverse.HasInverse) return;
            inverse.Invert();
            var localEye = inverse.Transform(eye);
            double depth = Round(book.halfDepth * 1000) / 1000;
            double pixels = PhysicalScale();
            DrawContour(dc, matrix, eye, depth, localEye, pixels);
        }

        private double PhysicalScale()
        {
            double pixels = VisualTreeHelper.GetDpi(this).DpiScaleY;
            if (PresentationSource.FromVisual(this)?.RootVisual is Visual root && root != this)
            {
                var transform = TransformToAncestor(root);
                pixels *= (transform.Transform(new Point(0, 1)) - transform.Transform(new Point())).Length;
            }
            return Max(.25, pixels);
        }

        private void DrawContour(DrawingContext dc, Matrix3D matrix, Point3D eye, double depth, Point3D localEye, double pixels)
        {
            // Width in physical pixels stays constant at all inspection scales.
            var pen = new Pen(book.cloth, 1.35 / pixels)
            {
                StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round
            };
            Point ProjectCorner(double x, double y, double z)
            {
                var p = matrix.Transform(new Point3D(x, y, z));
                double k = ActualHeight / 2.22 * Distance / (Distance - p.Z);
                return new Point(ActualWidth / 2 + p.X * k, ActualHeight / 2 - (p.Y - eye.Y) * k);
            }
            const double left = -.7209, right = .7334;
            for (int side = -1; side <= 1; side += 2)
            {
                double z = side * depth;
                bool boardVisible = side * localEye.Z > depth;
                for (int end = -1; end <= 1; end += 2)
                {
                    if (boardVisible != (end * localEye.Y > 1))
                        dc.DrawLine(pen, ProjectCorner(left, end, z), ProjectCorner(right, end, z));
                    double x = end < 0 ? left : right;
                    if (boardVisible != (end * (localEye.X - x) > 0))
                        dc.DrawLine(pen, ProjectCorner(x, -1, z), ProjectCorner(x, 1, z));
                }
            }
        }

        protected override void OnRender(DrawingContext dc)
        {
            // Keep the generated jacket's vector frame in the free-rotation pass.
            // Stop before the old front-only treatment if the back faces us.
            if (book.orbit.HasValue)
            {
                DrawOrbitEdges(dc);
                var inverse = book.volume.Transform.Value;
                inverse.Invert();
                if (inverse.Transform(book.camera.Position).Z <= book.halfDepth) return;
            }

            if (book.cloth is not SolidColorBrush cloth || book.halfDepth <= 0) return;
            double width = .95 / (VisualTreeHelper.GetDpi(this).DpiScaleX * (1 + 1.4 * book.Lift));
            if (rim?.Brush != cloth || width != strokeWidth)
            {
                strokeWidth = width;
                rim = new Pen(cloth, width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
                rim.Freeze();
            }
            var m = book.volume.Transform.Value;
            var eye = book.camera.Position;
            var depth = Round(book.halfDepth * 1000) / 1000;
            Point Project(double x, double y, double z)
            {
                var p = m.Transform(new Point3D(x, y, z));
                var scale = ActualHeight / 2.22 * Distance / (Distance - p.Z);
                return new Point(ActualWidth / 2 + p.X * scale, ActualHeight / 2 - (p.Y - eye.Y) * scale);
            }
            void Edge(double y, double z) => dc.DrawLine(rim, Project(-.7209, y, z), Project(.7334, y, z));
            var eyeY = (eye.Y * m.M22 + Distance * m.M23);
            // Keep the inset frame out of the 3D texture: its thin rules alias under minification.
            if (book.Cover is not { Width: > 0, Height: > 0 })
            {
                var color = cloth.Color;
                var foil = color.R * .3 + color.G * .6 + color.B * .1 > 139 ? Brushes.Black : Brushes.Wheat;
                const double left = -.721 + 1.454 * (Hinge + 45) / 720;
                const double right = -.721 + 1.454 * 675 / 720;
                const double top = .91;
                var frame = new StreamGeometry();
                using (var path = frame.Open())
                {
                    path.BeginFigure(Project(left, top, depth), false, true);
                    path.LineTo(Project(right, top, depth), true, true);
                    path.LineTo(Project(right, -top, depth), true, true);
                    path.LineTo(Project(left, -top, depth), true, true);
                }
                frame.Freeze();
                double pixels = PhysicalScale();
                // The frame is already a vector path. Filter only its coverage,
                // never the title, by integrating four subpixel offsets.
                double rule = Max(ActualHeight * .012 / 2.22, 1.35 / pixels);
                var pen = new Pen(foil, rule) { LineJoin = PenLineJoin.Round };
                pen.Freeze();
                if (book.inspection)
                {
                    // Opacity chosen so four overlapping samples yield 80% coverage.
                    double radius = .32 / pixels;
                    var tint = new SolidColorBrush(foil.Color) { Opacity = 1 - Pow(.2, .25) };
                    tint.Freeze();
                    var sample = new Pen(tint, rule) { LineJoin = PenLineJoin.Round };
                    sample.Freeze();
                    for (int x = -1; x <= 1; x += 2)
                        for (int y = -1; y <= 1; y += 2)
                        {
                            dc.PushTransform(new TranslateTransform(x * radius, y * radius));
                            dc.DrawGeometry(null, sample, frame);
                            dc.Pop();
                        }
                }
                else
                {
                    dc.PushOpacity(.8);
                    dc.DrawGeometry(null, pen, frame);
                    dc.Pop();
                }
            }
            // The shelf pose exposes the actual boards; additional strokes cover the paper.
            if (!book.inspection) return;
            if (book.orbit.HasValue) return;
            if (eyeY >= -1 && eyeY <= 1) Edge(1, depth);
            // Leave the lower silhouette to the mesh and its contact shadow.
            if (eyeY < -1)
            {
                var y = Sign(eyeY);
                if (y < 0) Edge(y, depth);
                Edge(y, -depth);
                // The rounded spine already closes the ends; a straight chord crosses the binding.
            }
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        if (Lift >= 1 || halfDepth <= 0) return;

        // Project the four corners of the binding onto the same screen plane as the model.
        var matrix = volume.Transform.Value;
        var scale = ActualHeight / 2.22;
        Point Foot(double x, double z)
        {
            var p = matrix.Transform(new Point3D(x, -1, z));
            var factor = scale * Distance / (Distance - p.Z);
            return new Point(ActualWidth / 2 + p.X * factor,
                ActualHeight / 2 - (p.Y - camera.Position.Y) * factor);
        }
        var footprint = new StreamGeometry();
        using (var path = footprint.Open())
        {
            path.BeginFigure(Foot(-.7338, halfDepth), true, true);
            path.LineTo(Foot(.7338, halfDepth), true, true);
            path.LineTo(Foot(.7338, -halfDepth), true, true);
            path.LineTo(Foot(-.7338, -halfDepth), true, true);
        }
        footprint.Freeze();
        // A short soft cast to the right, with the darkest contact at the binding.
        dc.PushOpacity(Pow(1 - Lift, 3));
        dc.PushTransform(new TranslateTransform(3, -.6));
        foreach (var pen in CastShadow) dc.DrawGeometry(pen.Brush, pen, footprint);
        dc.Pop();
        foreach (var pen in ContactShadow) dc.DrawGeometry(pen.Brush, pen, footprint);
        dc.Pop();
    }

    static Pen ShadowLayer(double radius, byte alpha)
    {
        var pen = new Pen(new SolidColorBrush(Color.FromArgb(alpha, 19, 10, 6)), 2 * radius)
        { LineJoin = PenLineJoin.Round };
        pen.Freeze();
        return pen;
    }
    static readonly Pen[] CastShadow = [ShadowLayer(8, 4), ShadowLayer(6, 7), ShadowLayer(4, 11), ShadowLayer(2, 14)];
    static readonly Pen[] ContactShadow = [ShadowLayer(3, 12), ShadowLayer(1.8, 25), ShadowLayer(.85, 53)];
    private void AnimateTurn(double target)
    {
        if (!SystemParameters.ClientAreaAnimation) { SetValue(TurnProperty, target); return; }
        BeginAnimation(TurnProperty, new DoubleAnimation(target, TimeSpan.FromMilliseconds(target > 0 ? 190 : 280))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        });
    }

    private static readonly DependencyProperty LiftProperty = DependencyProperty.Register("Lift", typeof(double), typeof(ShelfBook),
        new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender, (d, _) => ((ShelfBook)d).UpdateJacket()));
    private double Lift => (double)GetValue(LiftProperty);
    private bool inspection;
    internal void Fly(bool opening, Duration duration, ShelfBook source)
    {

        if (opening)
        {
            inspection = true;
            // The zoom template may already have been arranged as a shelf tile.
            // Detach its retained strip before changing pose or loading the full cover.
            if (head.Parent is Grid grid) grid.Children.Remove(head);
            // Keep the same cloth when the higher resolution cover arrives.
            if (source.Cover != null && source.cloth is SolidColorBrush binding) inspectionColor = binding.Color;
            Changed();
        }
        // The copy starts at the actual hover angle, then settles without overshoot.
        if (opening) SetValue(TurnProperty, source.Turn);
        var target = opening ? .22 : source.Turn;
        if (!SystemParameters.ClientAreaAnimation)
        {
            SetValue(TurnProperty, target);
            SetValue(LiftProperty, opening ? 1d : 0d);
            return;
        }
        var ease = new SineEase { EasingMode = EasingMode.EaseInOut };
        BeginAnimation(TurnProperty, new DoubleAnimation(Turn, target, duration) { EasingFunction = ease });
        BeginAnimation(LiftProperty, new DoubleAnimation(Lift, opening ? 1 : 0, duration) { EasingFunction = ease });
    }

    private Point aim;
    private Point Angle { get; set; }
    private bool tracking;
    private TimeSpan? lastFrame;

    private double Pitch => Angle.Y * Lift;
    internal void Tilt(Point target)
    {
        aim = target;
        if (tracking || !IsLoaded || (aim - Angle).LengthSquared < .000004) return;
        tracking = true;
        Unloaded += StopTilt;
        CompositionTarget.Rendering += AdvanceTilt;
    }

    private void AdvanceTilt(object? sender, EventArgs e)
    {
        var now = ((RenderingEventArgs)e).RenderingTime;
        if (now == lastFrame) return;
        var dt = lastFrame is { } previous ? Math.Clamp((now - previous).TotalSeconds, 0, .05) : 1d / 120;
        lastFrame = now;
        // Consume only the most recent pointer sample, independently of the mouse polling rate.
        Angle += (aim - Angle) * (1 - Math.Exp(-dt / .064));
        if ((aim - Angle).LengthSquared < .000004)
        {
            Angle = aim;
            StopTilt(this, EventArgs.Empty);
        }
        UpdateJacket();
    }

    private void StopTilt(object? sender, EventArgs e)
    {
        CompositionTarget.Rendering -= AdvanceTilt;
        Unloaded -= StopTilt;
        tracking = false;
        lastFrame = null;
    }

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<BitmapSource, SolidColorBrush> ColorsByImage = new();
    static Color Sample(BitmapSource image)
    {
        // Bound the palette scratch buffer even for large inspection scans.
        var scale = Min(1d, 96d / Max(image.PixelWidth, image.PixelHeight));
        if (scale < 1 && Min(image.PixelWidth, image.PixelHeight) * scale >= 1)
            image = new TransformedBitmap(image, new ScaleTransform(scale, scale));
        var bmp = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        int w = bmp.PixelWidth, h = bmp.PixelHeight; var data = new byte[w * h * 4]; bmp.CopyPixels(data, w * 4, 0);
        var bins = new Dictionary<int, (double Weight, double R, double G, double B)>();
        for (int y = 0; y < h; y += Max(1, h / 70)) for (int x = 0; x < w; x += Max(1, w / 52))
        {
            int i = (y * w + x) * 4, r = data[i + 2], g = data[i + 1], b = data[i];
            double hi = Max(r, Max(b, g)), lo = Min(r, Min(b, g)); if (hi < 23 || lo > 218) continue;
            double weight = (1 + (hi - lo) / 28) * (x < w * .16 || x > w * .84 || y < h * .1 || y > h * .9 ? 2 : 1);
            int key = (r / 48) * 100 + (g / 48) * 10 + b / 48; var a = bins.GetValueOrDefault(key);
            bins[key] = (a.Weight + weight, a.R + r * weight, a.G + g * weight, a.B + b * weight);
        }
        if (bins.Count == 0) return Color.FromRgb(51, 58, 67);
        var t = bins.Values.MaxBy(v => v.Weight); double avg = (t.R + t.G + t.B) / 3;
        byte Channel(double c) => (byte)Clamp((avg + 1.32 * (c - avg)) / t.Weight * .85 + 12, 14, 209);
        return Color.FromRgb(Channel(t.R), Channel(t.G), Channel(t.B));
    }

    // The key is weak so eviction from the thumbnail cache also releases its 3D materials.
    sealed record CachedJacket(string Title, int? Pages, double Depth, Brush Cloth, Model3DCollection Models);
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<BitmapSource, CachedJacket> Jackets = new();
    // The hinge ends at mesh X = -.6413 (39.5 of 720 texture units).
    // Center print on the flat board, leaving the fold in binding cloth.
    const double Hinge = 42, PrintWidth = 720 - Hinge, PrintCenter = Hinge + PrintWidth / 2;
    // A portrait scan can bleed into the margins. Square audio art often has
    // lettering right at the edges, so keep its entire composition in view.
    static void DrawPrint(DrawingContext dc, ImageSource cover, Color binding, bool inspection)
    {
        var bitmap = cover as BitmapSource;
        double aspect = bitmap == null ? cover.Width / cover.Height : (double)bitmap.PixelWidth / bitmap.PixelHeight;
        if (bitmap != null && Abs(aspect - 1) < .025 && bitmap.PixelWidth >= 144)
        {
            bitmap = RemoveSoftSides(bitmap);
            cover = bitmap;
            aspect = (double)bitmap.PixelWidth / bitmap.PixelHeight;
        }
        double ratio = aspect * .72 / .727;
        double w = Min(1000 * ratio, PrintWidth), h = w / ratio;
        if (bitmap != null && (w < PrintWidth - .5 || h < 999.5))
        {
            bool sides = w < PrintWidth - .5;
            double gap = sides ? (PrintWidth - w) / 2 : (1000 - h) / 2;
            // Small margins: sample a low-frequency edge rather than smearing
            // individual strokes, faces or lettering into the binding.
            if (gap <= 65)
            {
                var scale = Min(1d, 48d / Max(bitmap.PixelWidth, bitmap.PixelHeight));
                BitmapSource reduced = scale < 1 ? new TransformedBitmap(bitmap, new ScaleTransform(scale, scale)) : bitmap;
                for (int k = 0; k < 2; k++)
                {
                    var source = sides ? new Int32Rect(k * (reduced.PixelWidth - 1), 0, 1, reduced.PixelHeight)
                        : new Int32Rect(0, k * (reduced.PixelHeight - 1), reduced.PixelWidth, 1);
                    var area = sides ? new Rect(k == 0 ? Hinge : 720 - gap - 1, 0, gap + 1, 1000)
                        : new Rect(Hinge, k == 0 ? 0 : 999 - gap, PrintWidth, gap + 1);
                    dc.DrawImage(new CroppedBitmap(reduced, source), area);
                }
            }
            else
            {
                // A square illustration becomes an inset on a darker cloth board.
                Color Tint(double f) => Color.FromRgb((byte)(binding.R * f), (byte)(binding.G * f), (byte)(binding.B * f));
                var panel = new LinearGradientBrush(Tint(.13), Tint(.26), sides ? 90 : 0);
                panel.GradientStops.Add(new GradientStop(Tint(.13), 1));
                panel.GradientStops[1].Offset = .5;
                dc.DrawRectangle(panel, null, new Rect(Hinge, 0, PrintWidth, 1000));
                var foil = new SolidColorBrush(Color.FromArgb(170, 228, 198, 139));
                for (int k = 0; k < 2; k++)
                {
                    if (sides)
                    {
                        double x = k == 0 ? Hinge + gap - 9 : 720 - gap + 7;
                        dc.DrawRectangle(foil, null, new Rect(x, 0, 2, 1000));
                        continue;
                    }
                    double y = k == 0 ? gap / 2 : 1000 - gap / 2;
                    // Keep the decorative rules legible when the jacket is reduced to shelf size.
                    double ruleHeight = inspection ? 2 : 6;
                    double ruleTop = y + 1 - ruleHeight / 2;
                    dc.DrawRectangle(foil, null, new Rect(PrintCenter - 114, ruleTop, 98, ruleHeight));
                    dc.DrawRectangle(foil, null, new Rect(PrintCenter + 16, ruleTop, 98, ruleHeight));
                    dc.PushTransform(new RotateTransform(45, PrintCenter, y + 1));
                    dc.DrawRectangle(foil, null, new Rect(PrintCenter - 5, y - 4, 10, 10));
                    dc.Pop();
                }
            }
        }
        dc.DrawImage(cover, new Rect(PrintCenter - w / 2, (1000 - h) / 2, w, h));
    }

    // A subset of square thumbnails contains a portrait framed by two blurred
    // copies. Require a hard, symmetric seam AND low detail on both sides.
    static BitmapSource RemoveSoftSides(BitmapSource bitmap)
    {
        int w = bitmap.PixelWidth, h = bitmap.PixelHeight;
        var gray = new FormatConvertedBitmap(bitmap, PixelFormats.Gray8, null, 0);
        var line = new byte[w];
        var jumps = new int[w];
        var detail = new int[w];
        for (int i = 1; i <= 40; i++)
        {
            gray.CopyPixels(new Int32Rect(0, h * i / 41, w, 1), line, w, 0);
            for (int x = 1; x < w - 1; x++)
            {
                jumps[x] += Min(40, Abs(line[x] - line[x - 1]));
                detail[x] += Min(40, Abs(2 * line[x] - line[x - 1] - line[x + 1]));
            }
        }
        int best = 0, score = 0;
        for (int x = w / 10; x < w / 5; x++)
        {
            int opposite = Max(jumps[w - x], Max(jumps[w - x - 1], jumps[w - x + 1]));
            int strength = Min(jumps[x], opposite);
            if (strength > score) { best = x; score = strength; }
        }
        if (score < 200) return bitmap;
        double Energy(int start, int end)
        {
            int sum = 0;
            for (int i = start; i < end; i++) sum += detail[i];
            return (double)sum / (end - start);
        }
        double center = Energy(best + 3, w - best - 3);
        if (Max(Energy(2, best - 3), Energy(w - best + 3, w - 2)) > center * .36) return bitmap;
        var portrait = new CroppedBitmap(bitmap, new Int32Rect(best, 0, w - 2 * best, h));
        portrait.Freeze();
        return portrait;
    }

    void Prepare()
    {
        var name = SpineTitle ?? string.Empty;
        var thumbnail = inspection ? null : Cover as BitmapSource;
        if (thumbnail != null && Jackets.TryGetValue(thumbnail, out var saved) &&
            saved.Title == name && saved.Pages == Pages)
        {
            halfDepth = saved.Depth;
            cloth = saved.Cloth;
            volume.Children = saved.Models;
            return;
        }
        var color = inspectionColor ?? (Cover is BitmapSource image ? ColorsByImage.GetValue(image, static b => new SolidColorBrush(Sample(b))).Color : (BindingBrush as SolidColorBrush)?.Color ?? Colors.DarkSlateGray);
        cloth = new SolidColorBrush(color);
        var foil = color.R * .3 + color.G * .6 + color.B * .1 > 139 ? Brushes.Black : Brushes.Wheat;
        var front = new DrawingGroup();
        using (var dc = front.Open())
        {
            dc.DrawRectangle(cloth, null, new Rect(0, 0, 720, 1000));
            if (Cover is { Width: > 0, Height: > 0 } cover)
            {
                DrawPrint(dc, cover, color, inspection);
            }
            else
            {

                var label = new FormattedText(name, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Georgia"), 86, foil, 1) { MaxTextWidth = 580, MaxLineCount = 7, TextAlignment = TextAlignment.Center, Trimming = TextTrimming.CharacterEllipsis };
                dc.DrawText(label, new Point(PrintCenter - label.MaxTextWidth / 2, (1000 - label.Height) / 2));
            }
        }
        Brush artwork = new DrawingBrush(front);
        if (Cover is BitmapSource scan && (!inspection || scan.PixelWidth > 240))
        {
            // Rasterize once at source detail rather than letting WPF choose the
            // resolution of a nested DrawingBrush during each zoom transform.
            // Feed the shelf mesh a detailed texture, not a pre-shrunk screen image.
            int width = inspection ? Clamp((int)Ceiling(scan.PixelWidth * 720 / PrintWidth), 720, 1152) : 432;
            int height = (int)Round(width * 1000d / 720);
            var visual = new DrawingVisual();
            RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
            using (var dc = visual.RenderOpen())
            {
                dc.PushTransform(new ScaleTransform(width / 720d, height / 1000d));
                dc.DrawDrawing(front);
                dc.Pop();
            }
            var texture = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            texture.Render(visual);
            texture.Freeze();
            artwork = new ImageBrush(texture);
        }
        var lettering = SpineTexture(name, color, foil, inspection);
        // Preserve the board gauge and taper the growth of the paper block for long volumes.
        var count = Pages is > 0 ? Pages.Value : 320;
        halfDepth = .095 + .195 * count / (count + 460d);
        Build(artwork, lettering);
        if (thumbnail != null)
        {
            Jackets.Remove(thumbnail);
            Jackets.Add(thumbnail, new(name, Pages, halfDepth, cloth, volume.Children));
        }
    }
    // At shelf scale the cut may be just a few pixels deep. Broad tonal bands
    // stay stable under foreshortening, unlike subpixel random page stripes.
    // Bounded UI-thread LRU: container recycling must not rasterize the same title repeatedly.
    private readonly record struct SpineKey(string Title, Color Color, bool Large);
    private static readonly Dictionary<SpineKey, LinkedListNode<(SpineKey Key, ImageBrush Brush)>> textures = new();
    private static readonly LinkedList<(SpineKey Key, ImageBrush Brush)> recent = new();

    private static (SpineKey Key, ImageBrush Brush)? lastInspection;
    private static ImageBrush SpineTexture(string name, Color color, Brush foil, bool inspection)
    {
        var key = new SpineKey(name, color, inspection);
        if (inspection && lastInspection is { } lastMap && lastMap.Key == key) return lastMap.Brush;
        if (textures.TryGetValue(key, out var cached))
        {
            recent.Remove(cached);
            recent.AddFirst(cached);
            return cached.Value.Brush;
        }
        var cloth = new SolidColorBrush(color);
        var visual = new DrawingGroup(); using (var dc = visual.Open())
        {
            dc.DrawRectangle(cloth, null, new Rect(0, 0, 1440, 240));

            foreach (int x in new[] { 66, 82, 1358, 1374 }) dc.DrawLine(new Pen(foil, 4), new(x, 32), new(x, 208));
            var text = new FormattedText(name, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface(new FontFamily("Georgia"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal), 82, foil, 1) { MaxTextWidth = 1190, MaxLineCount = 1, TextAlignment = TextAlignment.Center, Trimming = TextTrimming.CharacterEllipsis }; dc.DrawText(text, new(125, 120 - text.Height / 2));
        }
        // Rasterize once per title at a stable resolution. The cover is projected at
        // a steep angle; prefilter across its width before the GPU samples the text.
        int width = inspection ? 1152 : 216;
        int height = inspection ? 192 : 22;
        var high = new DrawingVisual();
        TextOptions.SetTextRenderingMode(high, TextRenderingMode.Grayscale);
        using (var dc = high.RenderOpen())
        {
            dc.PushTransform(new ScaleTransform(width * 2d / 1440, height * 4d / 240));
            dc.DrawDrawing(visual);
            dc.Pop();
        }
        var bitmap = new RenderTargetBitmap(width * 2, height * 4, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(high);
        // Filter a scanline at a time. Keep the 2x4 box filter and avoid a multi-MiB scratch array.
        var rowBuffer = System.Buffers.ArrayPool<byte>.Shared.Rent(width * 32);
        var filtered = new WriteableBitmap(width, height, 96, 96, PixelFormats.Pbgra32, null);
        try
        {
            for (int y = 0; y < height; y++)
            {
                bitmap.CopyPixels(new Int32Rect(0, y * 4, width * 2, 4), rowBuffer, width * 8, 0);
                for (int x = 0; x < width; x++)
                for (int c = 0; c < 4; c++)
                {
                    int src = x * 8 + c, sum = 0;
                    for (int row = 0; row < 4; row++, src += width * 8)
                        sum += rowBuffer[src] + rowBuffer[src + 4];
                    rowBuffer[x * 4 + c] = (byte)((sum + 4) / 8);
                }
                filtered.WritePixels(new Int32Rect(0, y, width, 1), rowBuffer, width * 4, 0);
            }
        }
        finally { System.Buffers.ArrayPool<byte>.Shared.Return(rowBuffer); }
        filtered.Freeze();
        var brush = new ImageBrush(filtered);
        brush.Freeze();
        if (inspection)
        {
            lastInspection = (key, brush);
            return brush;
        }
        textures[key] = recent.AddFirst((key, brush));
        if (textures.Count > 128 && recent.Last is { } last)
        {
            textures.Remove(last.Value.Key);
            recent.RemoveLast();
        }
        return brush;
    }

    static Brush Paper()
    {
        var brush = new LinearGradientBrush { StartPoint = new(0, 0), EndPoint = new(0, 1) };
        brush.GradientStops.Add(new(Color.FromRgb(175, 157, 132), 0));
        brush.GradientStops.Add(new(Color.FromRgb(229, 216, 192), .17));
        brush.GradientStops.Add(new(Color.FromRgb(245, 236, 216), .46));
        brush.GradientStops.Add(new(Color.FromRgb(236, 225, 204), .78));
        brush.GradientStops.Add(new(Color.FromRgb(182, 163, 136), 1));
        brush.Freeze();
        return brush;
    }

    record struct Vertex(Point3D P, Vector3D N, int Material);
    static readonly Vertex[] source = ReadModel();
    static Vertex[] ReadModel()
    {
        using var reader = new BinaryReader(typeof(ShelfBook).Assembly.GetManifestResourceStream("Book.bin")!);
        if (reader.BaseStream.Length != 612 * 28) throw new InvalidDataException();
        return Enumerable.Range(0, 612).Select(_ => new Vertex(new(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle()), new(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle()), reader.ReadInt32())).ToArray();
    }
    // Share frozen geometry across recycled tiles and the inspection view.
    static readonly Dictionary<int, MeshGeometry3D[]> Shapes = new();
    static MeshGeometry3D[] Shape(int thickness)
    {
        if (Shapes.TryGetValue(thickness, out var cached)) return cached;
        var halfDepth = thickness / 1000d;
        var parts = Enumerable.Range(0, 4).Select(_ => new MeshGeometry3D()).ToArray();
        const double core = .06738;
        double scale = (halfDepth - (.09035 - core)) / core;
        for (int k = 0; k < source.Length; k += 3)
        {
            var a = source[k].P; var b = source[k + 1].P; var c = source[k + 2].P;
            var face = Vector3D.CrossProduct(b - a, c - a); face.Normalize();
            int part = source[k].Material;
            // The imported page mesh includes the two short inner spine returns.
            // Keep them in the binding material, including in plain-cover mode.
            if (part == 1 && Max(a.X, Max(b.X, c.X)) < -.71 &&
               Abs((a.Y + b.Y + c.Y) / 3) > .97 && Abs(face.X) > .99)
            {
                part = 0;
            }
            if (source[k].Material == 0)
            {
                if (face.X < -.85 && Max(a.X, Max(b.X, c.X)) < -.719) part = 3;
                else if (face.Z > .8 && Min(a.Z, Min(b.Z, c.Z)) > .085) part = 2;
            }
            var mesh = parts[part];
            for (int n = k; n < k + 3; n++)
            {
                var (v, normal, _) = source[n];
                var uv = part switch
                {
                    3 => new Point((v.Y + 1) / 2, Clamp(.5 + v.Z / .1807, 0, 1)),
                    2 => new Point(Clamp((v.X + .721) / 1.454, 0, 1), (1 - v.Y) / 2),
                    1 => new Point(Abs(face.X) > .7 ? (v.Y + 1) / 2 : (v.X + .74) / 1.48, .5 + v.Z / (2 * core)),
                    _ => new Point(0, 0)
                };
                if (Abs(v.Z) < core) { normal.Z /= scale; normal.Normalize(); }
                // Reduce the head and tail overhang for the shelf projection. Move the
                // shared ring on both materials together, including the inner spine returns.
                if (Abs(v.Y) < .99) v.Y *= .988 / .9744;
                v.Z += (scale - 1) * Clamp(v.Z, -core, core);
                mesh.TriangleIndices.Add(mesh.Positions.Count); mesh.Positions.Add(v); mesh.Normals.Add(normal); mesh.TextureCoordinates.Add(uv);
            }
        }
        foreach (var part in parts) part.Freeze();
        return Shapes[thickness] = parts;
    }
    void Build(Brush artwork, Brush lettering)
    {
        var models = new Model3DCollection();
        Brush[] brushes = [cloth, paper, artwork, lettering];
        var parts = Shape((int)Round(halfDepth * 1000));
        for (int i = 0; i < parts.Length; i++)
        {
            if (parts[i].Positions.Count == 0) continue;
            var mat = new MaterialGroup { Children = { new DiffuseMaterial(brushes[i]), Highlight } };
            var model = new GeometryModel3D(parts[i], mat) { BackMaterial = mat }; model.Freeze();
            models.Add(model);
        }
        models.Freeze();
        volume.Children = models;
    }
}
