using System.Windows;
using MovieManager.Modules.Movies.Views;

namespace MovieManager.Modules.Movies.Views;

/// <summary>Open a saved official saga from the movie details page.</summary>
public sealed class OfficialSagaCollectionWindow : Window
{
    public OfficialSagaCollectionWindow(int collectionId)
    {
        Title = "کالکشن رسمی TMDB و فیلم‌های مجموعه";
        Width = 1240;
        Height = 780;
        MinWidth = 920;
        MinHeight = 620;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = System.Windows.Media.Brushes.Black;
        Content = new OfficialSagaCollectionsBrowser { InitialCollectionId = collectionId };
    }
}
