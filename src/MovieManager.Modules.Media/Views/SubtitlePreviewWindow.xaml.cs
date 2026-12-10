using System.Windows;

namespace MovieManager.Modules.Media.Views;

public partial class SubtitlePreviewWindow : Window
{
    public SubtitlePreviewWindow(string fileName, string filePath, string content)
    {
        InitializeComponent();
        FileNameText.Text = fileName;
        FilePathText.Text = filePath;
        ContentBox.Text = content;
    }
}
