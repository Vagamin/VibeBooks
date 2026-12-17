using System.Windows;
using System.Windows.Media;

namespace VibeBooks.App;

public sealed class BookshelfPanel : AdaptiveTileGrid
{
    // The container and drawing share one baseline so books always stand cleanly on the board.
    public static Thickness BookMargin { get; } = new(8, 20, 8, 38);
    // The frame and scrollbars stay in viewport coordinates. Only the contents zoom.
    public static readonly DependencyProperty ZoomProperty = DependencyProperty.RegisterAttached(
        "Zoom", typeof(double), typeof(BookshelfPanel), new FrameworkPropertyMetadata(1d,
            FrameworkPropertyMetadataOptions.AffectsMeasure |
            FrameworkPropertyMetadataOptions.AffectsRender));
    public static double GetZoom(DependencyObject target) => (double)target.GetValue(ZoomProperty);
    public static void SetZoom(DependencyObject target, double value) => target.SetValue(ZoomProperty, value);
    protected override double TargetColumnWidth => BookSlot * GetZoom(this);
    protected override double GetRowHeight(double columnWidth) => ShelfHeight * GetZoom(this);
    public const double ShelfHeight = 252;

    public static readonly DependencyProperty NicheProperty = Register(nameof(Niche));
    public static readonly DependencyProperty LedgeProperty = Register(nameof(Ledge));
    public static readonly DependencyProperty EdgeProperty = Register(nameof(Edge));
    public static readonly DependencyProperty DeckProperty = Register(nameof(Deck));
    public static readonly DependencyProperty GrainProperty = Register(nameof(Grain));
    public Brush? Niche { get => (Brush?)GetValue(NicheProperty); set => SetValue(NicheProperty, value); }
    public Brush? Ledge { get => (Brush?)GetValue(LedgeProperty); set => SetValue(LedgeProperty, value); }
    public Brush? Edge { get => (Brush?)GetValue(EdgeProperty); set => SetValue(EdgeProperty, value); }
    public Brush? Deck { get => (Brush?)GetValue(DeckProperty); set => SetValue(DeckProperty, value); }
    public Brush? Grain { get => (Brush?)GetValue(GrainProperty); set => SetValue(GrainProperty, value); }

    private static readonly Brush UnderShelfShadow = Shade(84, 0);
    private static readonly Brush DeckLight = CreateDeckLight();
    private static readonly Brush OverheadShadow = Shade(32, 0);
    private static readonly Brush BackCornerAO = Shade(0, 48);
    private static readonly Brush SideLeftShade = HorizontalShade(42, 0);
    private static readonly Brush SideRightShade = HorizontalShade(0, 42);
    private static readonly Brush NicheWarmth = CreateNicheWarmth();
    private static readonly Brush Linen = CreateLinen();
    private static readonly Brush WoodGrain = CreateWoodGrain();
    private static readonly Pen BackCrease = CreatePen(Color.FromArgb(65, 0, 0, 0), 1.0);
    private static readonly Pen FrontBottomShadow = CreatePen(Color.FromArgb(95, 0, 0, 0), 1.0);

    private static DependencyProperty Register(string name) => DependencyProperty.Register(name, typeof(Brush), typeof(BookshelfPanel),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    // Keep cover geometry at its natural size. Changing the zoom no longer
    // measures every book's template or rebuilds its drawing at a new size.
    private const double BookSlot = 150;
    private readonly ScaleTransform bookScale = new();
    protected override Size ChildSize(double width, double height) => new(BookSlot, ShelfHeight);

    protected override void PlaceChild(UIElement child, int index, Rect cell)
    {
        // Change rows atomically. Independent horizontal animations can move
        // a book into the slot just occupied by a book from the next row.
        if (child.RenderTransform != bookScale)
        {
            child.RenderTransformOrigin = new Point(.5, 0);
            child.RenderTransform = bookScale;
        }
        double left = cell.Left + (cell.Width - BookSlot) * .5;
        child.Arrange(new Rect(left, cell.Top, BookSlot, ShelfHeight));
    }
    private readonly RectangleGeometry viewport = new() { RadiusX = 10, RadiusY = 10 };

    protected override Size ArrangeOverride(Size finalSize)
    {
        var zoom = GetZoom(this);
        bookScale.ScaleX = bookScale.ScaleY = zoom;
        var size = base.ArrangeOverride(finalSize);
        // Round the viewport, including the scrolling children, not each individual bay.
        var bounds = new Rect(0, 0, size.Width, Math.Min(size.Height, Math.Max(0, ExtentHeight - VerticalOffset)));
        if (viewport.Rect != bounds) viewport.Rect = bounds;
        if (Clip != viewport) Clip = viewport;
        InvalidateVisual();
        return size;
    }

    protected override void OnRender(DrawingContext dc)
    {
        double zoom = GetZoom(this);
        var width = RenderSize.Width / zoom;
        if (width < 24) return;
        var first = Math.Max(0, (int)(VerticalOffset / RowHeight));
        var end = Math.Min(TotalRows, (int)Math.Ceiling((VerticalOffset + RenderSize.Height) / RowHeight) + 1);

        // At 23 degrees yaw and 15 degrees pitch the far corner of a thick
        // book projects about 31 DIPs behind its nearest contact point.
        const double rearDepth = 35, frontDepth = 11;
        const double deckDepth = rearDepth + frontDepth;
        const double boardThickness = 11;


        dc.PushTransform(new ScaleTransform(zoom, zoom));
        for (var row = first; row < end; row++)
        {
            var top = row * ShelfHeight - VerticalOffset / zoom;
            var seat = top + ShelfHeight - BookMargin.Bottom;
            var backWallY = seat - rearDepth;          // where the back wall meets the shelf surface
            var frontLipY = backWallY + deckDepth;

            // 1. Recessed alcove back wall with overhead & side ambient occlusion.
            // Continue the wall up to the previous board, including its cast shadow.
            var ceiling = row == 0 ? top : top - BookMargin.Bottom + frontDepth + boardThickness;
            var bay = new Rect(0, ceiling, width, backWallY - ceiling);
            dc.DrawRectangle(Niche, null, bay);
            dc.DrawRectangle(NicheWarmth, null, bay);
            dc.DrawRectangle(Linen, null, bay);
            dc.DrawRectangle(row == 0 ? OverheadShadow : UnderShelfShadow, null, new Rect(0, ceiling, width, 33));
            dc.DrawRectangle(BackCornerAO, null, new Rect(0, backWallY - 22, width, 22));
            var sideWidth = Math.Min(28 / zoom, width * .12);
            dc.DrawRectangle(SideLeftShade, null, new Rect(0, ceiling, sideWidth, bay.Height));
            dc.DrawRectangle(SideRightShade, null, new Rect(width - sideWidth, ceiling, sideWidth, bay.Height));

            // Full-width deck and flush ends: no transparent wedges at the side walls.
            var deck = new Rect(0, backWallY, width, deckDepth);
            dc.DrawRectangle(Deck, null, deck);
            dc.DrawRectangle(DeckLight, null, deck);
            dc.DrawRectangle(WoodGrain, null, deck);
            dc.DrawRectangle(SideLeftShade, null, new Rect(0, backWallY, sideWidth, deckDepth));
            dc.DrawRectangle(SideRightShade, null, new Rect(width - sideWidth, backWallY, sideWidth, deckDepth));
            dc.DrawLine(BackCrease, new Point(0, backWallY + .5), new Point(width, backWallY + .5));

            // 3. Front wooden fascia (edge of the board) with crisp top bevel & underside shadow.
            var fascia = new Rect(0, frontLipY, width, boardThickness);
            dc.DrawRectangle(Ledge, null, fascia);
            dc.DrawRectangle(DeckLight, null, fascia);
            dc.DrawRectangle(WoodGrain, null, fascia);
            dc.DrawRectangle(Edge, null, new Rect(0, frontLipY, width, 1.0));
            dc.DrawRectangle(Grain, null, new Rect(0, frontLipY + boardThickness - 1, width, 1));
            dc.DrawLine(FrontBottomShadow, new Point(0, frontLipY + boardThickness + .5), new Point(width, frontLipY + boardThickness + .5));

            // 4. Cast shadow falling onto the niche below this shelf board.
            if (row == TotalRows - 1) dc.DrawRectangle(UnderShelfShadow, null, new Rect(0, frontLipY + boardThickness, width, 16));
        }
        dc.Pop();
    }


    private static Brush Shade(byte top, byte bottom)
    {
        var brush = new LinearGradientBrush(Color.FromArgb(top, 0, 0, 0), Color.FromArgb(bottom, 0, 0, 0), new Point(0, 0), new Point(0, 1));
        brush.Freeze();
        return brush;
    }

    private static Brush HorizontalShade(byte left, byte right)
    {
        var brush = new LinearGradientBrush(Color.FromArgb(left, 0, 0, 0), Color.FromArgb(right, 0, 0, 0), new Point(0, 0), new Point(1, 0));
        brush.Freeze();
        return brush;
    }

    private static Brush CreateLinen()
    {
        // One small, seamless texture shared across all rows. No per-scroll noise generation.
        const int side = 192;
        var pixels = new byte[side * side * 4];
        var random = new Random(7381);
        var warp = Enumerable.Range(0, side).Select(_ => random.Next(-4, 5)).ToArray();
        for (var y = 0; y < side; y++)
        {
            var weft = random.Next(-3, 4);
            for (var x = 0; x < side; x++)
            {
                var value = warp[x] + weft + random.Next(-7, 8);
                var i = (y * side + x) * 4;
                pixels[i] = pixels[i + 1] = pixels[i + 2] = value > 0 ? (byte)255 : (byte)0;
                pixels[i + 3] = (byte)Math.Abs(value);
            }
        }
        var tile = System.Windows.Media.Imaging.BitmapSource.Create(side, side, 96, 96, PixelFormats.Bgra32, null, pixels, side * 4);
        var brush = new ImageBrush(tile) { ViewportUnits = BrushMappingMode.Absolute, Viewport = new Rect(0, 0, side, side), TileMode = TileMode.Tile };
        brush.Freeze();
        return brush;
    }

    private static Brush CreateNicheWarmth()
    {
        var brush = new RadialGradientBrush(Color.FromArgb(36, 255, 224, 173), Color.FromArgb(0, 255, 224, 173))
        {
            Center = new Point(.46, .08), GradientOrigin = new Point(.46, .08), RadiusX = .66, RadiusY = 1.04
        };
        brush.Freeze();
        return brush;
    }

    private static Pen CreatePen(Color color, double thickness)
    {
        var pen = new Pen(new SolidColorBrush(color), thickness);
        pen.Freeze();
        return pen;
    }

    private static Brush CreateDeckLight()
    {
        var light = new LinearGradientBrush { StartPoint = new Point(), EndPoint = new Point(1, 0) };
        light.GradientStops.Add(new GradientStop(Color.FromArgb(54, 37, 17, 8), 0));
        light.GradientStops.Add(new GradientStop(Color.FromArgb(30, 255, 211, 151), .38));
        light.GradientStops.Add(new GradientStop(Color.FromArgb(12, 255, 216, 173), .73));
        light.GradientStops.Add(new GradientStop(Color.FromArgb(62, 32, 16, 9), 1));
        light.Freeze();
        return light;
    }

    private static Brush CreateWoodGrain()
    {
        var group = new DrawingGroup();
        using (var dc = group.Open())
        {
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, 480, 16));
            var dark = new Pen(new SolidColorBrush(Color.FromArgb(20, 28, 16, 8)), .55);
            var light = new Pen(new SolidColorBrush(Color.FromArgb(18, 255, 232, 198)), .5);
            for (var line = 0; line < 5; line++)
            {
                var y = 1.5 + line * 3.1;
                var geometry = new StreamGeometry();
                using (var path = geometry.Open())
                {
                    path.BeginFigure(new Point(0, y), false, false);
                    path.BezierTo(new Point(150, y - 1.8), new Point(310, y + 1.8), new Point(480, y), true, false);
                }
                dc.DrawGeometry(null, line % 2 == 0 ? dark : light, geometry);
            }
        }
        var brush = new DrawingBrush(group)
        {
            TileMode = TileMode.Tile, Viewport = new Rect(0, 0, 480, 16), ViewportUnits = BrushMappingMode.Absolute,
            Viewbox = new Rect(0, 0, 480, 16), ViewboxUnits = BrushMappingMode.Absolute
        };
        brush.Freeze();
        return brush;
    }
}
