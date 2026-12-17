using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace VibeBooks.App;

public class AdaptiveTileGrid : VirtualizingPanel, IScrollInfo
{
    protected virtual Size ChildSize(double width, double height) => new(width, height);
    protected virtual void PlaceChild(UIElement child, int index, Rect cell) => child.Arrange(cell);
    protected virtual double TargetColumnWidth => 146;
    protected virtual double GetRowHeight(double columnWidth) => Math.Ceiling(Math.Max(0, columnWidth - 20) * 1.5) + 68;
    protected double RowHeight { get; private set; } = 1;
    protected int TotalRows { get; private set; }
    public int Columns { get; private set; } = 1;
    private int anchorBook;
    private double anchorOffset = -1;

    protected override Size MeasureOverride(Size availableSize)
    {
        var owner = ItemsControl.GetItemsOwner(this);
        var count = owner?.Items.Count ?? 0;
        var width = double.IsFinite(availableSize.Width) ? availableSize.Width : TargetColumnWidth;
        // Preserve the book at the top when zoom changes the number of columns.
        int oldColumns = Columns;
        double oldRowHeight = RowHeight;
        Columns = Math.Max(1, (int)(width / TargetColumnWidth));
        var columnWidth = width / Columns;
        // Tile margins and frame take 20 DIPs horizontally. Reserve room for both text lines.
        var rowHeight = RowHeight = GetRowHeight(columnWidth);
        TotalRows = (int)Math.Ceiling(count / (double)Columns);
        double extent = TotalRows * rowHeight;
        double height = double.IsFinite(availableSize.Height) ? availableSize.Height : extent;
        double top = VerticalOffset / oldRowHeight;
        if (anchorOffset != VerticalOffset || anchorBook >= count)
            anchorBook = (int)top * oldColumns;
        double requestedOffset = VerticalOffset;
        if (oldColumns != Columns || oldRowHeight != rowHeight)
            requestedOffset = (anchorBook / Columns + (top - Math.Floor(top))) * rowHeight;
        var offset = Math.Clamp(requestedOffset, 0, Math.Max(0, extent - height));
        anchorOffset = offset;
        if (ExtentHeight != extent || ViewportHeight != height || ViewportWidth != width || VerticalOffset != offset)
        {
            ExtentHeight = extent;
            ViewportHeight = height;
            ViewportWidth = width;
            VerticalOffset = offset;
            ScrollOwner?.InvalidateScrollInfo();
        }

        // Keep an extra row on either side to avoid churning containers during small scrolls.
        int first = Math.Max(0, (int)(VerticalOffset / rowHeight) - 1) * Columns;
        int end = Math.Min(count, ((int)Math.Ceiling((VerticalOffset + height) / rowHeight) + 1) * Columns);
        var children = InternalChildren; // Accessing the collection connects the panel to its generator.
        var generator = ItemContainerGenerator;
        for (int i = children.Count - 1; i >= 0; i--)
        {
            var position = new GeneratorPosition(i, 0);
            int index = generator.IndexFromGeneratorPosition(position);
            if (index >= first && index < end) continue;
            if (generator is IRecyclingItemContainerGenerator recycling) recycling.Recycle(position, 1);
            else generator.Remove(position, 1);
            RemoveInternalChildRange(i, 1);
        }

        if (first < end)
        {
            var start = generator.GeneratorPositionFromIndex(first);
            int childIndex = start.Offset == 0 ? start.Index : start.Index + 1;
            using (generator.StartAt(start, GeneratorDirection.Forward, true))
                for (int index = first; index < end; index++, childIndex++)
                {
                    var child = (UIElement)generator.GenerateNext(out bool generated);
                    if (generated || childIndex >= children.Count || !ReferenceEquals(children[childIndex], child))
                    {
                        InsertInternalChild(childIndex, child);
                        generator.PrepareItemContainer(child);
                    }
                    child.Measure(ChildSize(columnWidth, rowHeight));
                }
        }
        return new Size(width, Math.Min(height, extent));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var width = finalSize.Width / Columns;
        for (int i = 0; i < InternalChildren.Count; i++)
        {
            int index = ItemContainerGenerator.IndexFromGeneratorPosition(new GeneratorPosition(i, 0));
            if (index < 0) continue;
            PlaceChild(InternalChildren[i], index, new Rect(index % Columns * width, index / Columns * RowHeight - VerticalOffset, width, RowHeight));
        }
        return finalSize;
    }

    protected override void OnItemsChanged(object sender, ItemsChangedEventArgs args)
    {
        switch (args.Action)
        {
            case System.Collections.Specialized.NotifyCollectionChangedAction.Remove:
            case System.Collections.Specialized.NotifyCollectionChangedAction.Replace:
                if (args.ItemUICount > 0) RemoveInternalChildRange(args.Position.Index, args.ItemUICount);
                break;
            case System.Collections.Specialized.NotifyCollectionChangedAction.Move:
                if (args.ItemUICount > 0) RemoveInternalChildRange(args.OldPosition.Index, args.ItemUICount);
                break;
        }
        base.OnItemsChanged(sender, args);
        InvalidateMeasure();
    }

    protected override void BringIndexIntoView(int index)
    {
        var top = index / Columns * RowHeight;
        if (top < VerticalOffset || RowHeight > ViewportHeight) SetVerticalOffset(top);
        else if (top + RowHeight > VerticalOffset + ViewportHeight) SetVerticalOffset(top + RowHeight - ViewportHeight);
    }

    public Rect MakeVisible(Visual visual, Rect rectangle)
    {
        if (rectangle.IsEmpty || visual == this || !IsAncestorOf(visual)) return Rect.Empty;
        var bounds = visual.TransformToAncestor(this).TransformBounds(rectangle);
        if (bounds.Top < 0) SetVerticalOffset(VerticalOffset + bounds.Top);
        else if (bounds.Bottom > ViewportHeight && bounds.Height <= ViewportHeight) SetVerticalOffset(VerticalOffset + bounds.Bottom - ViewportHeight);
        return new Rect(0, 0, ViewportWidth, ViewportHeight);
    }

    public bool CanHorizontallyScroll { get; set; }
    public bool CanVerticallyScroll { get; set; }
    public double ExtentWidth => ViewportWidth;
    public double ExtentHeight { get; private set; }
    public double ViewportWidth { get; private set; }
    public double ViewportHeight { get; private set; }
    public double HorizontalOffset => 0;
    public double VerticalOffset { get; private set; }
    public ScrollViewer? ScrollOwner { get; set; }
    public void SetVerticalOffset(double offset)
    {
        offset = Math.Clamp(offset, 0, Math.Max(0, ExtentHeight - ViewportHeight));
        if (VerticalOffset == offset) return;
        VerticalOffset = offset;
        InvalidateMeasure();
        ScrollOwner?.InvalidateScrollInfo();
    }
    public void SetHorizontalOffset(double offset) { }
    public void LineUp() => SetVerticalOffset(VerticalOffset - 16);
    public void LineDown() => SetVerticalOffset(VerticalOffset + 16);
    public void MouseWheelUp() => ScrollWheel(-1);
    public void MouseWheelDown() => ScrollWheel(1);
    private void ScrollWheel(int direction)
    {
        var lines = SystemParameters.WheelScrollLines;
        SetVerticalOffset(VerticalOffset + direction * (lines < 0 ? ViewportHeight : 16d * lines));
    }
    public void PageUp() => SetVerticalOffset(VerticalOffset - ViewportHeight);
    public void PageDown() => SetVerticalOffset(VerticalOffset + ViewportHeight);
    public void LineLeft() { }
    public void LineRight() { }
    public void MouseWheelLeft() { }
    public void MouseWheelRight() { }
    public void PageLeft() { }
    public void PageRight() { }
}

// A tile keeps its natural width across column changes. Extra space belongs
// at the outer edges, not between adjacent covers.
public sealed class CoverTileGrid : AdaptiveTileGrid
{
    private readonly ScaleTransform tileScale = new();
    private double Zoom => BookshelfPanel.GetZoom(this);
    // The item template already includes 20 DIPs of horizontal padding.
    // Share the outer margins while preserving the cover and caption sizes.
    private double NaturalWidth => base.TargetColumnWidth;
    private double NaturalHeight => base.GetRowHeight(NaturalWidth);
    private const double SharedMargin = 4;
    protected override double TargetColumnWidth => (NaturalWidth - SharedMargin) * Zoom;
    protected override double GetRowHeight(double columnWidth) => NaturalHeight * Zoom;
    protected override Size ChildSize(double width, double height) => new(NaturalWidth, NaturalHeight);

    protected override Size ArrangeOverride(Size finalSize)
    {
        tileScale.ScaleX = tileScale.ScaleY = Zoom;
        return base.ArrangeOverride(finalSize);
    }

    protected override void PlaceChild(UIElement child, int index, Rect cell)
    {
        if (child.RenderTransform != tileScale)
        {
            child.RenderTransformOrigin = new Point(.5, 0);
            child.RenderTransform = tileScale;
        }
        // Center the full grid, keeping incomplete rows aligned to its first column.
        double pitch = Math.Min(cell.Width, TargetColumnWidth + 4 * Zoom);
        double inset = (cell.Width - pitch) * Columns / 2;
        double center = inset + (index % Columns + .5) * pitch;
        child.Arrange(new Rect(center - NaturalWidth / 2, cell.Top, NaturalWidth, NaturalHeight));
    }
}