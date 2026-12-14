using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;

namespace VibeBooks.App;

/// <summary>
/// Renders a book standing slightly angled on a shelf in three-quarter perspective:
/// spine on the left, front cover turned toward the viewer, paper visible along the top,
/// and soft ambient + contact shadows cast onto the wooden board below.
/// </summary>
public sealed class ShelfBook : Decorator
{
    private const int DefaultPages = 300;
    private const double MaxThickness = 26;
    private const double HeadRoom = 14;
    private const double SideRoom = 26;

    // Three-quarter foreshortening: the cover faces slightly right so the left spine is visible,
    // and recedes a touch at the top/right to read as a real physical object on a shelf.
    private const double CoverYawFactor = 0.93;
    private const double CoverRiseTilt = -4.0;

    private Size face;
    private readonly MatrixTransform jacketTransform = new();

    public static readonly DependencyProperty CoverProperty = DependencyProperty.Register(nameof(Cover), typeof(ImageSource),
        typeof(ShelfBook), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender,
            (d, _) => ((ShelfBook)d).UpdateArtwork()));
    public ImageSource? Cover { get => (ImageSource?)GetValue(CoverProperty); set => SetValue(CoverProperty, value); }

    public static readonly DependencyProperty BindingBrushProperty = DependencyProperty.Register(nameof(BindingBrush), typeof(Brush),
        typeof(ShelfBook), new FrameworkPropertyMetadata(Brushes.DarkSlateGray, FrameworkPropertyMetadataOptions.AffectsRender,
            (d, _) => ((ShelfBook)d).UpdateArtwork()));
    public Brush BindingBrush { get => (Brush)GetValue(BindingBrushProperty); set => SetValue(BindingBrushProperty, value); }

    public static readonly DependencyProperty BookIdProperty = DependencyProperty.Register(nameof(BookId), typeof(Guid), typeof(ShelfBook),
        new FrameworkPropertyMetadata(Guid.Empty, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));
    public Guid BookId { get => (Guid)GetValue(BookIdProperty); set => SetValue(BookIdProperty, value); }

    public static readonly DependencyProperty PagesProperty = DependencyProperty.Register(nameof(Pages), typeof(int?), typeof(ShelfBook),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, (d, _) => ((ShelfBook)d).UpdateJacket()));
    public int? Pages { get => (int?)GetValue(PagesProperty); set => SetValue(PagesProperty, value); }

    internal static double GetBindingDepth(int? pages)
    {
        var count = pages is > 0 ? pages.Value : DefaultPages;
        return 7 + (MaxThickness - 7) * count / (count + 420d);
    }

    private static readonly DependencyPropertyKey MountedArtworkPropertyKey = DependencyProperty.RegisterReadOnly(nameof(MountedArtwork), typeof(bool), typeof(ShelfBook), new PropertyMetadata(false));
    public static readonly DependencyProperty MountedArtworkProperty = MountedArtworkPropertyKey.DependencyProperty;
    public bool MountedArtwork => (bool)GetValue(MountedArtworkProperty);

    private static readonly DependencyPropertyKey JacketBrushPropertyKey = DependencyProperty.RegisterReadOnly(nameof(JacketBrush), typeof(Brush), typeof(ShelfBook), new PropertyMetadata(Brushes.DarkSlateGray));
    public static readonly DependencyProperty JacketBrushProperty = JacketBrushPropertyKey.DependencyProperty;
    public Brush JacketBrush => (Brush)GetValue(JacketBrushProperty);

    private static readonly DependencyPropertyKey SpineBrushPropertyKey = DependencyProperty.RegisterReadOnly(nameof(SpineBrush), typeof(Brush), typeof(ShelfBook), new PropertyMetadata(Brushes.DarkSlateGray));
    public static readonly DependencyProperty SpineBrushProperty = SpineBrushPropertyKey.DependencyProperty;
    public Brush SpineBrush => (Brush)GetValue(SpineBrushProperty);

    private static readonly DependencyProperty TurnProperty = DependencyProperty.Register("Turn", typeof(double), typeof(ShelfBook),
        new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender, (d, _) => ((ShelfBook)d).UpdateJacket()));
    private double Turn => (double)GetValue(TurnProperty);

    public static readonly DependencyProperty IsEngagedProperty = DependencyProperty.Register(nameof(IsEngaged), typeof(bool), typeof(ShelfBook),
        new PropertyMetadata(false, (d, e) => ((ShelfBook)d).AnimateTurn((bool)e.NewValue ? 1 : 0)));
    public bool IsEngaged { get => (bool)GetValue(IsEngagedProperty); set => SetValue(IsEngagedProperty, value); }

    private uint Variant => unchecked((uint)BookId.GetHashCode());
    private bool Hardback => Pages is >= 420 || Variant % 5 != 0;

    public static readonly DependencyProperty SpineTitleProperty = DependencyProperty.Register(nameof(SpineTitle), typeof(string), typeof(ShelfBook),
        new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsRender, (d, _) => ((ShelfBook)d).lettering = null));
    public string SpineTitle { get => (string)GetValue(SpineTitleProperty); set => SetValue(SpineTitleProperty, value); }
    private FormattedText? lettering;
    private static readonly Typeface Serif = new("Georgia");
    // Opposite bevels: the exposed lip catches light, the inner fold stays dark.
    private static readonly Brush InnerLining = Gradient(false, (0, "#70FFF3DC"), (.24, "#37FFEAC9"), (1, "#71190803"));
    private static readonly Brush EdgeLight = Gradient(true, (0, "#12FFFFFF"), (.5, "#89FFF1D8"), (1, "#4824120B"));
    private static readonly Brush FineLeaves = LeafLayers(4);
    private static readonly Brush DenseLeaves = LeafLayers(7);
    private static Brush LeafLayers(int count)
    {
        var brush = new LinearGradientBrush { StartPoint = new Point(), EndPoint = new Point(0, 1) };
        for (int i = 0; i < count; i++)
        {
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(54, 107, 77, 46), (i + .1) / count));
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(108, 255, 255, 247), (i + .43) / count));
        }
        brush.Freeze();
        return brush;
    }
    private static readonly Brush RearBevel = Gradient(false, (0, "#41100C08"), (.24, "#64FFF6E7"),
        (.55, "#16FFFFFF"), (.78, "#401C130D"), (1, "#AD130E09"));
    private static readonly Brush FrontBevel = Gradient(false, (0, "#C0100B07"), (.30, "#60201610"),
        (.55, "#12FFFFFF"), (.77, "#65FFF5E4"), (1, "#58120D08"));
    private static readonly Brush BoardShadow = Gradient(false, (0, "#9A301D0E"), (.065, "#35301D0E"),
        (.19, "#00301D0E"), (.77, "#00301D0E"), (.92, "#49301D0E"), (1, "#C027170B"));
    private static readonly Brush Cloth = Gradient(true, (0, "#880E0C0A"), (.13, "#24000000"),
        (.26, "#56FFF6E4"), (.46, "#20FFFAEF"), (.73, "#2C000000"), (.88, "#750E0905"), (.96, "#19FFF5E0"), (1, "#44000000"));
    private static readonly Brush EndShade = Gradient(false, (0, "#49FFEDD1"), (.08, "#00FFFFFF"), (.78, "#00000000"), (1, "#5A100B07"));
    private static readonly Brush Paper = Gradient(false, (0, "#B7A68F"), (.22, "#E9DDC7"), (.49, "#F5EAD6"), (.54, "#EDE1CA"), (.61, "#F5EAD6"), (.85, "#EFE2CC"), (1, "#C9B89E"));
    private static readonly Brush Gutter = Gradient(true, (0, "#763C2919"), (.045, "#382E1E11"), (.16, "#00352412"), (.92, "#00FFF5DE"), (1, "#40FFF5DE"));
    private static readonly Brush CastShadow = Shadow(125);
    private static readonly Brush ContactShadow = Shadow(210);
    private static readonly Pen Thread = Stroke("#CBFFE2AB", .85);

    private double ImageRatio => Cover is { Width: > 0, Height: > 0 } cover ? cover.Width / cover.Height : 0;

    // Recycled containers and the zoom presenter share immutable colour samples.
    // Weak keys allow the thumbnail cache to evict the bitmap independently.
    private sealed record Palette(Brush Jacket, Brush Spine);
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<BitmapSource, Palette> Palettes = new();

    private void UpdateArtwork()
    {
        SetValue(MountedArtworkPropertyKey, ImageRatio is > 0 and (< .53 or > .73));
        if (Cover is not BitmapSource { PixelWidth: > 4, PixelHeight: > 4 } bitmap)
        {
            SetValue(JacketBrushPropertyKey, BindingBrush);
            SetValue(SpineBrushPropertyKey, BindingBrush);
            return;
        }

        if (bitmap.IsFrozen && Palettes.TryGetValue(bitmap, out var palette))
        {
            SetValue(JacketBrushPropertyKey, palette.Jacket);
            SetValue(SpineBrushPropertyKey, palette.Spine);
            return;
        }
        var source = bitmap.Format == PixelFormats.Bgra32 ? bitmap : new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0);
        var pixels = new byte[4];

        // Sample average color across the artwork for boards and back cloth.
        var (r, g, b, weight) = (0, 0, 0, 0);
        for (var y = 1; y <= 3; y++)
        for (var x = 1; x <= 3; x += 2)
        {
            source.CopyPixels(new Int32Rect(x * (bitmap.PixelWidth - 1) / 4, y * (bitmap.PixelHeight - 1) / 4, 1, 1), pixels, 4, 0);
            var alpha = pixels[3];
            r += pixels[2] * alpha; g += pixels[1] * alpha; b += pixels[0] * alpha; weight += alpha;
        }

        // Sample the leftmost strip of the cover so the spine seamlessly wraps the front cover.
        var (sr, sg, sb, sw) = (0, 0, 0, 0);
        var sampleX = Math.Max(1, bitmap.PixelWidth / 28);
        for (var y = 1; y <= 5; y++)
        {
            source.CopyPixels(new Int32Rect(sampleX, y * (bitmap.PixelHeight - 1) / 6, 1, 1), pixels, 4, 0);
            var alpha = pixels[3];
            sr += pixels[2] * alpha; sg += pixels[1] * alpha; sb += pixels[0] * alpha; sw += alpha;
        }

        if (weight == 0) { SetValue(JacketBrushPropertyKey, BindingBrush); SetValue(SpineBrushPropertyKey, BindingBrush); return; }

        Color Tint(int rr, int gg, int bb, int ww, double light) =>
            Color.FromRgb((byte)Math.Clamp(rr / ww * light, 0, 255), (byte)Math.Clamp(gg / ww * light, 0, 255), (byte)Math.Clamp(bb / ww * light, 0, 255));

        var cloth = new LinearGradientBrush(Tint(r, g, b, weight, .85), Tint(r, g, b, weight, .56), new Point(0, 0), new Point(1, 1));
        cloth.Freeze();
        SetValue(JacketBrushPropertyKey, cloth);

        if (sw == 0) { SetValue(SpineBrushPropertyKey, cloth); return; }
        var spineBrush = new LinearGradientBrush(Tint(sr, sg, sb, sw, .63), Tint(sr, sg, sb, sw, .44), new Point(0, 0), new Point(0, 1));
        spineBrush.Freeze();
        SetValue(SpineBrushPropertyKey, spineBrush);
        if (bitmap.IsFrozen) Palettes.TryAdd(bitmap, new Palette(cloth, spineBrush));
    }

    protected override Size MeasureOverride(Size constraint)
    {
        var imageRatio = ImageRatio;
        var aspect = imageRatio is >= .53 and <= .73 ? imageRatio : .65 + (Variant % 4) * .012;
        var height = Math.Min(170 + (Variant % 4) * 3, Math.Max(0, constraint.Height - HeadRoom));
        var width = Math.Min(Math.Min(114, height * aspect), Math.Max(0, constraint.Width - SideRoom));
        face = new Size(width, width / aspect);
        Child?.Measure(face);
        return new Size(face.Width + SideRoom, face.Height + HeadRoom);
    }

    protected override Size ArrangeOverride(Size size)
    {
        if (Child is { } child)
        {
            child.Arrange(new Rect(face));
            child.RenderTransform = jacketTransform;
        }
        UpdateJacket();
        return size;
    }

    private void AnimateTurn(double target)
    {
        if (!SystemParameters.ClientAreaAnimation) { SetValue(TurnProperty, target); return; }
        BeginAnimation(TurnProperty, new DoubleAnimation(target, TimeSpan.FromMilliseconds(target > 0 ? 220 : 280))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        });
    }

    private static readonly DependencyProperty LiftProperty = DependencyProperty.Register("Lift", typeof(double), typeof(ShelfBook),
        new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender, (d, _) => ((ShelfBook)d).UpdateJacket()));
    private double Lift => (double)GetValue(LiftProperty);
    internal void Fly(bool opening, Duration duration, ShelfBook source)
    {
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
    private double Yaw => Turn + .53 * Angle.X * Lift;
    private double Pitch => Angle.Y * Lift;
    private double Spine => Math.Min(face.Width * .26, (5.6 + GetBindingDepth(Pages) * .91) * (1 - .39 * Yaw));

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
        InvalidateVisual();
    }

    private void StopTilt(object? sender, EventArgs e)
    {
        CompositionTarget.Rendering -= AdvanceTilt;
        Unloaded -= StopTilt;
        tracking = false;
        lastFrame = null;
    }

    private Matrix GetProjection()
    {
        var scale = CoverYawFactor + (1 - CoverYawFactor) * Yaw;
        var hinge = (face.Width + SideRoom - face.Width * scale + Spine) / 2;
        var rise = CoverRiseTilt * (1 - .85 * Yaw) / Math.Max(60, face.Width);
        var shear = .011 * Angle.X * Lift;
        return new Matrix(scale, rise, shear, 1 + .012 * Pitch,
            hinge - shear * face.Height / 2 + Angle.X * Lift * 2, HeadRoom + 1.5 * Pitch);
    }

    private void UpdateJacket() => jacketTransform.Matrix = GetProjection();

    protected override void OnRender(DrawingContext dc)
    {
        var w = face.Width;
        var h = face.Height;
        if (w < 5 || h < 10) return;
        var m = GetProjection();
        var a = m.Transform(new Point(0, 0));
        var b = m.Transform(new Point(w, 0));
        var c = m.Transform(new Point(w, h));
        var d = m.Transform(new Point(0, h));
        // The back board recedes to the left. The fore edge is hidden from this angle.
        var depth = new Vector(-Spine, -Math.Clamp(GetBindingDepth(Pages) * .39 + .65 + Lift * .65 - Pitch * 2.45, 2.3, HeadRoom + 1.5 * Pitch + m.M12 * w - .5));
        var back = a + depth;
        var foot = d + depth;
        var span = c.X - foot.X;
        var center = foot.X + span / 2;
        if (Lift > 0)
        {
            dc.PushOpacity(Lift * .75);
            dc.DrawEllipse(CastShadow, null, new Point(center + 6 - Angle.X * 5, d.Y + 2), span * .56, 10);
            dc.Pop();
        }
        dc.PushOpacity(1 - Lift);
        dc.DrawEllipse(CastShadow, null, new Point(center + 8, d.Y - 3), span * .62, 11);
        dc.PushTransform(new MatrixTransform(1, m.M12 / m.M11, 0, 1, d.X, d.Y));
        dc.DrawEllipse(ContactShadow, null, new Point((c.X - d.X) / 2, 0), (c.X - d.X) * .61, 3.4);
        dc.Pop();
        dc.DrawEllipse(ContactShadow, null, d + depth * .4, Spine * .84, 3.2);
        dc.Pop();

        // Quadratic section swept along the spine. The projected bulge points
        // towards the viewer (down and left); both ends share the same profile.
        var axis = d - a;
        var shoulder = a;
        var chord = back - shoulder;
        var roundness = Hardback ? .22 : .16;
        var across = (b - a) / w;
        var bow = Math.Min(w * .065, GetBindingDepth(Pages) * roundness);
        var bulge = -across * bow;
        Point Section(double t) => shoulder + chord * t + bulge * (4 * t * (1 - t));
        var control = shoulder + chord * .5 + bulge * 2;
        // Work in the plane of the top edge. Translate the same quadratic profile
        // across the text block: convex at the binding, concave at the fore edge.
        var gauge = Math.Clamp((Hardback ? 2.65 : 1.6) / GetBindingDepth(Pages), .09, .235);

        var rim = Hardback ? 1.45 : .95;
        var inset = gauge;
        // The rear board has a visible inside face. Work in projected coordinates
        // so its upright edge stays parallel to the spine even when tilted.
        var overhang = Math.Min(w * .06, Hardback ? 3.2 : 2.25);
        var pageEnd = w - overhang;
        var reveal = axis * (Math.Min(overhang * .65, -depth.Y * .21) / h);
        var round = bow * 4 * inset * (1 - inset);
        var middle = 2 * bow - round;
        Point Edge(double x, double y) => back + across * x - depth * y;
        var rear = Edge(w, gauge);
        var front = Edge(w, 1 - gauge);
        var paperStart = rear + reveal - across * overhang;
        var paperStop = front - across * overhang;
        var cut = Math.Min(bow * 1.65, Spine * (1 - 2 * gauge) * .42);
        var cutMid = paperStart + (paperStop - paperStart) * .5 - across * cut;
        // The rear board extends down behind the pages. Its upright edge remains
        // visible until the curved paper silhouette crosses it. Paint it first
        // so the paper itself occludes the corner at every viewing angle.
        var upright = axis / h;
        var rearHeight = (front.Y - rear.Y - (front.X - rear.X) * across.Y / across.X)
            / (upright.Y - upright.X * across.Y / across.X);
        var inside = new Rect(-2 * overhang, 0, 2 * overhang, rearHeight + 1);
        dc.PushTransform(new MatrixTransform(across.X, across.Y, upright.X, upright.Y, rear.X, rear.Y));
        dc.DrawRectangle(Brushes.Black, null, inside);
        dc.PushOpacity(.76);
        dc.DrawRectangle(JacketBrush, null, inside);
        dc.Pop();
        dc.Pop();

        var backing = new StreamGeometry();
        using (var path = backing.Open())
        {
            path.BeginFigure(back, true, true);
            path.LineTo(b + depth - across * 1.1, true, false);
            path.QuadraticBezierTo(b + depth, rear, true, false);
            path.LineTo(rear + reveal, true, false);
            path.LineTo(paperStart, true, false);
            path.QuadraticBezierTo(cutMid, paperStop, true, false);
            path.LineTo(front - across * .8, true, false);
            path.QuadraticBezierTo(front, b, true, false);
            path.LineTo(a + new Vector(1, 2), true, false);
            path.LineTo(d, true, false);
            path.LineTo(foot, true, false);
        }
        dc.DrawGeometry(JacketBrush, null, backing);
        dc.PushTransform(new MatrixTransform(m));
        dc.DrawRoundedRectangle(JacketBrush, null, new Rect(0, -.25, w, h + .25), 1.1, 1.1);
        dc.Pop();

        // The turn-in runs along the top and wraps down the outside corner.
        dc.PushTransform(new MatrixTransform(across.X, across.Y, reveal.X, reveal.Y, rear.X, rear.Y));
        dc.DrawRectangle(InnerLining, null, new Rect(-w, 0, w, 1));
        dc.DrawRectangle(EdgeLight, null, new Rect(-.7, 0, .7, 1));
        dc.Pop();

        // Map both edges of the paper to the recessed rear and the front lip.
        var root = Edge(0, gauge) + reveal;
        var run = paperStop - paperStart;
        dc.PushTransform(new MatrixTransform(across.X, across.Y, run.X, run.Y, root.X, root.Y));
        var block = new StreamGeometry();
        using (var path = block.Open())
        {
            path.BeginFigure(new Point(rim - round, 0), true, true);
            path.QuadraticBezierTo(new Point(rim - middle, .5), new Point(rim - round, 1), true, false);
            path.LineTo(new Point(pageEnd, 1), true, false);
            path.QuadraticBezierTo(new Point(pageEnd - cut, .5), new Point(pageEnd, 0), true, false);
        }
        dc.DrawGeometry(Paper, null, block);
        if (Lift > .01)
        {
            dc.PushOpacity(Lift);
            dc.DrawGeometry(Hardback ? DenseLeaves : FineLeaves, null, block);
            dc.Pop();
        }
        dc.DrawGeometry(Gutter, null, block);
        dc.DrawGeometry(BoardShadow, null, block);
        dc.Pop();
        dc.PushTransform(new MatrixTransform(m.M11, m.M12, -depth.X, -depth.Y, back.X, back.Y));
        var rearBoard = new Rect(0, 0, w, gauge);
        dc.DrawRoundedRectangle(JacketBrush, null, rearBoard, .8, gauge * .36);
        dc.DrawRoundedRectangle(RearBevel, null, rearBoard, .8, gauge * .36);
        var frontBoard = new Rect(0, 1 - gauge, w, gauge);
        dc.DrawRoundedRectangle(JacketBrush, null, frontBoard, .8, gauge * .36);
        dc.DrawRoundedRectangle(FrontBevel, null, frontBoard, .8, gauge * .36);
        dc.Pop();

        // The rolled head meets the rear board vertically, then eases into the
        // existing spine profile. Mask the square ends of the lining and bevel.
        var cloth = new StreamGeometry();
        using (var path = cloth.Open())
        {
            var join = 1 - Math.Min(.42, gauge + .19);
            var tangent = chord + bulge * (4 - 8 * join);
            var curl = Math.Min(1.2, -depth.Y * .19);
            path.BeginFigure(shoulder, true, true);
            path.QuadraticBezierTo(shoulder + (control - shoulder) * join, Section(join), true, false);
            // Turn around the rolled lip before descending along the outside edge.
            var crest = back + across * 1.05 - upright * .22;
            path.BezierTo(Section(join) + tangent * ((1 - join) * .43),
                crest + across * .85 + upright * curl, crest, true, false);
            path.QuadraticBezierTo(back - upright * .22, back + upright * curl, true, false);
            path.LineTo(foot, true, false);
            path.QuadraticBezierTo(control + axis, shoulder + axis, true, false);
        }
        dc.DrawGeometry(SpineBrush, null, cloth);
        dc.DrawGeometry(Cloth, null, cloth);
        dc.DrawGeometry(EndShade, null, cloth);
        if ((Spine < 8 && Lift <= 0) || h < 60) return;
        if (Hardback)
        {
            var rules = new StreamGeometry();
            using (var path = rules.Open())
            {
                Arc(path, 10, .15, .83);
                Arc(path, h - 13, .15, .83);
                Arc(path, h - 10, .15, .83);
            }
            dc.DrawGeometry(null, Thread, rules);
        }
        void Arc(StreamGeometryContext path, double y, double from, double to)
        {
            var offset = axis * (y / h);
            var start = Section(from) + offset;
            var tangent = chord + bulge * (4 - 8 * from);
            path.BeginFigure(start, false, false);
            path.QuadraticBezierTo(start + tangent * ((to - from) / 2), Section(to) + offset, true, false);
        }
        if (string.IsNullOrWhiteSpace(SpineTitle)) return;
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        if (lettering == null || lettering.PixelsPerDip != dpi || lettering.MaxTextWidth != h - 40)
            lettering = new FormattedText(SpineTitle, System.Globalization.CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight, Serif, 10, Brushes.Cornsilk, dpi)
            {
                MaxTextWidth = h - 40, MaxLineCount = 1, TextAlignment = TextAlignment.Center,
                Trimming = TextTrimming.CharacterEllipsis
            };
        // Fixed material coordinates keep the imprint attached as the book turns.
        var up = -axis / h;
        const double titleCenter = .37;
        var step = Math.Min(.055, 1.02 / (5.6 + GetBindingDepth(Pages) * .91));
        var origin = Section(titleCenter) + axis + up * 20;
        if (Lift <= 0)
        {
            // At shelf size the local tangent avoids building glyph paths for every tile.
            var tangent = -(chord + bulge * (4 - 8 * titleCenter)) * step;
            dc.PushTransform(new MatrixTransform(up.X, up.Y, tangent.X, tangent.Y, origin.X, origin.Y));
            dc.DrawText(lettering, new Point(0, -lettering.Height / 2));
            dc.Pop();
            return;
        }

        if (!ReferenceEquals(outlinedTitle, lettering))
        {
            var outline = lettering.BuildGeometry(new Point());
            var mid = outline.Bounds.Top + outline.Bounds.Height / 2;
            var flat = outline.GetFlattenedPathGeometry(.045, ToleranceType.Absolute);
            var contours = new List<Point[]>();
            foreach (var figure in flat.Figures)
            {
                var points = new List<Point> { figure.StartPoint };
                foreach (var segment in figure.Segments)
                {
                    if (segment is PolyLineSegment poly) points.AddRange(poly.Points);
                    else if (segment is LineSegment line) points.Add(line.Point);
                }
                // Subdivide long straight stems too: their ends alone would form a chord.
                var samples = new List<Point>();
                for (int i = 0; i < points.Count; i++)
                {
                    var p = points[i];
                    var delta = points[(i + 1) % points.Count] - p;
                    var count = Math.Max(1, (int)Math.Ceiling(Math.Abs(delta.Y) / 1.25));
                    for (int n = 0; n < count; n++)
                    {
                        var q = p + delta * ((double)n / count);
                        samples.Add(new Point(q.X, q.Y - mid));
                    }
                }
                contours.Add(samples.ToArray());
            }
            titleContours = contours.ToArray();
            titleFill = flat.FillRule;
            outlinedTitle = lettering;
        }
        Point OnSpine(Point p) => Section(titleCenter - p.Y * step) + axis + up * (20 + p.X);
        var imprint = new StreamGeometry { FillRule = titleFill };
        using (var path = imprint.Open())
        {
            foreach (var contour in titleContours)
            {
                path.BeginFigure(OnSpine(contour[0]), true, true);
                for (int i = 1; i < contour.Length; i++) path.LineTo(OnSpine(contour[i]), false, false);
            }
        }
        dc.DrawGeometry(Foil, null, imprint);
    }

    private FormattedText? outlinedTitle;
    private Point[][] titleContours = [];
    private FillRule titleFill;
    private static readonly Brush Foil = Gradient(true, (0, "#C1A677"), (.32, "#FFF4D3"), (.62, "#F6E5BD"), (1, "#BC9965"));

    private static Brush Gradient(bool horizontal, params (double at, string color)[] stops)
    {
        var brush = new LinearGradientBrush { StartPoint = new Point(), EndPoint = horizontal ? new Point(1, 0) : new Point(0, 1) };
        foreach (var (at, color) in stops) brush.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(color), at));
        brush.Freeze();
        return brush;
    }

    private static Pen Stroke(string color, double width)
    {
        var pen = new Pen(new SolidColorBrush((Color)ColorConverter.ConvertFromString(color)), width);
        pen.Freeze();
        return pen;
    }

    private static Brush Shadow(byte opacity)
    {
        var brush = new RadialGradientBrush(Color.FromArgb(opacity, 0, 0, 0), Color.FromArgb(0, 0, 0, 0));
        brush.Freeze();
        return brush;
    }
}
