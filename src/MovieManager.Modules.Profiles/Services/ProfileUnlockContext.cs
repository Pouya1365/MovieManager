namespace MovieManager.Modules.Profiles.Services;

public static class ProfileUnlockContext
{
    private static readonly HashSet<int> Unlocked = [];
    public static bool IsUnlocked(int profileId) => Unlocked.Contains(profileId);
    public static void MarkUnlocked(int profileId) => Unlocked.Add(profileId);
    public static void Clear() => Unlocked.Clear();
}
