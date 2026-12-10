using System.Windows.Controls;

namespace MovieManager.Contracts;

public interface IAppModule
{
    string Id { get; }
    string DisplayNameKey { get; }
    UserControl CreateView(IServiceProvider services);
}
