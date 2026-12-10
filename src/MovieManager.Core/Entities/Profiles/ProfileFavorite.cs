using System.IO;
namespace MovieManager.Core.Entities;

public sealed class ProfileFavorite
{
    public int Id { get; set; }
    public int ProfileId { get; set; }
    public UserProfile? Profile { get; set; }
    // Genre, Actor, Director, Movie
    public string FavoriteType { get; set; } = "Genre";
    public string Value { get; set; } = "";
    public int? TargetId { get; set; }
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
}
