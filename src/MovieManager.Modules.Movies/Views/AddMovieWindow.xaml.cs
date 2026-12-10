using System.Windows;
using MovieManager.Core.Entities;

namespace MovieManager.Modules.Movies.Views;

public partial class AddMovieWindow : Window
{
    public Movie? Movie { get; private set; }

    public AddMovieWindow()
    {
        InitializeComponent();
        OriginalTitleBox.Focus();
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(OriginalTitleBox.Text))
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Original title is required.", "Movie Manager", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        int? year = null;
        if (!string.IsNullOrWhiteSpace(YearBox.Text))
        {
            if (!int.TryParse(YearBox.Text, out var parsedYear) || parsedYear < 1888 || parsedYear > 2200)
            {
                MovieManager.Localization.LocalizedMessageBox.Show("Enter a valid release year.", "Movie Manager", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            year = parsedYear;
        }

        Movie = new Movie
        {
            TitleOriginal = OriginalTitleBox.Text.Trim(),
            TitleLocalized = string.IsNullOrWhiteSpace(PersianTitleBox.Text) ? null : PersianTitleBox.Text.Trim(),
            ReleaseYear = year,
            ImdbId = string.IsNullOrWhiteSpace(ImdbBox.Text) ? null : ImdbBox.Text.Trim()
        };
        DialogResult = true;
    }
}
