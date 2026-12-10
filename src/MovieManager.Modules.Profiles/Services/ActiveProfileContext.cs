using MovieManager.Core.Entities;

namespace MovieManager.Modules.Profiles.Services;

public static class ActiveProfileContext
{
    public static UserProfile? Current { get; private set; }
    public static event Action<UserProfile?>? Changed;

    public static void Set(UserProfile? profile)
    {
        Current = profile;
        MovieManager.Core.Entities.AuditActorContext.ProfileId = profile?.Id;
        Changed?.Invoke(profile);
    }
}
