using System.Windows;
using System.Windows.Controls;
using MovieManager.Core.Entities;
using MovieManager.Infrastructure.Repositories;

namespace MovieManager.Modules.People.Views;

public partial class AddCreditWindow : Window
{
    private readonly int _personId;
    private readonly PeopleRepository _repository = new();
    public MovieCredit? Credit { get; private set; }

    public AddCreditWindow(int personId)
    {
        InitializeComponent();
        _personId = personId;
        Loaded += async (_, _) =>
        {
            try { MovieBox.ItemsSource = await _repository.SearchMoviesAsync(); }
            catch (Exception ex)
            {
                MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "People", MessageBoxButton.OK, MessageBoxImage.Error);
                Close();
            }
        };
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (MovieBox.SelectedItem is not Movie movie)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Select a movie.", "People", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        Credit = new MovieCredit
        {
            MovieId = movie.Id,
            PersonId = _personId,
            CreditType = (CreditTypeBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Cast",
            CharacterName = NullIfEmpty(CharacterBox.Text),
            Department = NullIfEmpty(DepartmentBox.Text),
            Job = NullIfEmpty(JobBox.Text)
        };
        DialogResult = true;
    }

    private static string? NullIfEmpty(string value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
