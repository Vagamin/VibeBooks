using System.Windows;
using System.Windows.Media;

namespace VibeBooks.App;

internal partial class CoverPreviewWindow : Window
{
    public CoverPreviewWindow(string title, ImageSource image)
    {
        InitializeComponent();
        Height = Math.Min(Height, SystemParameters.WorkArea.Height - 24);
        BookTitle.Text = title;
        BookTitle.ToolTip = title;
        CoverImage.Source = image;
        SourceInitialized += (_, _) => MainWindow.ApplyDarkTitleBar(this);
    }
}
