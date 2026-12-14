using System.Windows;
using System.Windows.Controls;

namespace VibeBooks.App;

public sealed class BookCoverFrame : Border
{
    protected override Size MeasureOverride(Size constraint)
    {
        if (!double.IsFinite(constraint.Width)) return base.MeasureOverride(constraint);

        // Keep a portrait 2:3 cover while the adaptive grid changes column width.
        var size = new Size(constraint.Width, constraint.Width * 1.5);
        base.MeasureOverride(size);
        return size;
    }
}
