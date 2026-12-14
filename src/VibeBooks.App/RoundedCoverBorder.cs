using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace VibeBooks.App;

public sealed class RoundedCoverBorder : Border
{
    static RoundedCoverBorder() => CornerRadiusProperty.OverrideMetadata(typeof(RoundedCoverBorder),
        new FrameworkPropertyMetadata(new CornerRadius(8), FrameworkPropertyMetadataOptions.AffectsArrange));

    protected override Size ArrangeOverride(Size finalSize)
    {
        var size = base.ArrangeOverride(finalSize);
        if (Child is { } child)
        {
            // Border rounds its background, but ClipToBounds only clips the child to a rectangle.
            var radius = CornerRadius.TopLeft;
            var clip = new RectangleGeometry(new Rect(child.RenderSize), radius, radius);
            clip.Freeze();
            child.Clip = clip;
        }
        return size;
    }
}
