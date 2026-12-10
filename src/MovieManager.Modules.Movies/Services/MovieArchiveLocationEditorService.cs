using Microsoft.EntityFrameworkCore;
using MovieManager.Core.Entities;
using MovieManager.Infrastructure.Data;
using MovieManager.Modules.Profiles.Services;

namespace MovieManager.Modules.Movies.Services;

/// <summary>Archive choices shared with the physical inventory without duplicating its tables.</summary>
public static class MovieArchiveLocationEditorService
{
    public sealed record StorageChoice(int Id, string Code, string Name, string? RootPath)
    {
        public string Label => Code + " · " + Name;
    }
    public sealed record ContainerChoice(int Id, string Label);
    public sealed record FileArchiveInfo(int MovieFileId, int StorageUnitId, int? ContainerId,
        string? FolderPath, string? SlotLabel, string InventoryNumber);

    public static async Task<List<StorageChoice>> GetStorageAsync()
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        return await db.ArchiveStorageUnits.AsNoTracking().Where(x => x.IsActive)
            .OrderBy(x => x.Code).Select(x => new StorageChoice(x.Id, x.Code, x.Name, x.RootPath)).ToListAsync();
    }

    public static async Task<List<ContainerChoice>> GetContainersAsync(int storageId)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        return await db.ArchiveContainers.AsNoTracking().Where(x => x.StorageUnitId == storageId)
            .OrderBy(x => x.Code).Select(x => new ContainerChoice(x.Id,
                x.Code + (x.Label == null ? "" : " · " + x.Label))).ToListAsync();
    }

    public static async Task<List<FileArchiveInfo>> GetForMovieAsync(int movieId)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        return await (from a in db.ArchiveItemLocations.AsNoTracking()
                      join f in db.MovieFiles.AsNoTracking() on a.MovieFileId equals (int?)f.Id
                      where f.MovieId == movieId
                      select new FileArchiveInfo(f.Id, a.StorageUnitId, a.ContainerId,
                          a.FolderPath, a.SlotLabel, a.InventoryNumber)).ToListAsync();
    }

    public static async Task<StorageChoice> AddStorageAsync(string code, string name, string? rootPath)
    {
        await EnsureCanEditArchiveAsync();
        code = code.Trim().ToUpperInvariant();
        name = name.Trim();
        if (code.Length is < 1 or > 80 || name.Length is < 1 or > 200)
            throw new InvalidOperationException("کد و نام هارد را وارد کن (کد حداکثر ۸۰ کاراکتر).");
        rootPath = string.IsNullOrWhiteSpace(rootPath) ? null : rootPath.Trim();
        if (rootPath is not null && !System.IO.Path.IsPathFullyQualified(rootPath))
            throw new InvalidOperationException("ریشه هارد باید مسیر کامل باشد؛ مانند H:\\ یا H:\\Movies.");
        await using var db = DatabaseBootstrapper.CreateContext();
        if (await db.ArchiveStorageUnits.AnyAsync(x => x.Code == code))
            throw new InvalidOperationException("این کد هارد قبلاً ثبت شده است.");
        var storage = new ArchiveStorageUnit
        {
            Code = code, Name = name, DeviceType = "ExternalHdd", RootPath = rootPath
        };
        db.ArchiveStorageUnits.Add(storage);
        await db.SaveChangesAsync();
        return new StorageChoice(storage.Id, storage.Code, storage.Name, storage.RootPath);
    }

    // Keep the same PersonalArchive permissions for changes made through the movie editor.
    public static async Task EnsureCanEditArchiveAsync()
    {
        var profileId = ActiveProfileContext.Current?.Id;
        if (!profileId.HasValue) throw new UnauthorizedAccessException("ابتدا یک پروفایل فعال انتخاب کن.");
        await using var db = DatabaseBootstrapper.CreateContext();
        var security = await db.ProfileSecuritySettings.AsNoTracking()
            .FirstOrDefaultAsync(x => x.ProfileId == profileId.Value);
        if (security == null || !security.IsEnabled || security.Role == "ReadOnly")
            throw new UnauthorizedAccessException("این پروفایل اجازه ویرایش آرشیو را ندارد.");
        if (security.Role == "Administrator") return;
        var allowed = await db.ProfilePermissions.AsNoTracking()
            .AnyAsync(x => x.ProfileId == profileId.Value && x.CanEdit &&
                (x.ModuleKey == "PersonalArchive" || x.ModuleKey == "*"));
        if (!allowed) throw new UnauthorizedAccessException("پروفایل فعلی اجازه ویرایش آرشیو شخصی را ندارد.");
    }
}
