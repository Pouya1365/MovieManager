using System.Text;
using MovieManager.Infrastructure.Data;

namespace MovieManager.Infrastructure.Sync;

/// <summary>Creates one stable installation identity shared by all sync journal producers.</summary>
public static class DeviceIdentityProvider
{
    private static readonly object Gate = new();

    public static string GetOrCreateDeviceId()
    {
        lock (Gate)
        {
            var directory = Path.Combine(DatabaseBootstrapper.DataDirectory, "Sync");
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, "device-id.txt");
            if (File.Exists(path) && Guid.TryParse(File.ReadAllText(path).Trim(), out var existing))
                return existing.ToString("D");

            var id = Guid.NewGuid().ToString("D");
            var temp = path + ".tmp";
            File.WriteAllText(temp, id, Encoding.ASCII);
            File.Move(temp, path, true);
            return id;
        }
    }
}
