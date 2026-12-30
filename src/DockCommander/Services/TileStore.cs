using System.IO;
using System.Text.Json;
using DockCommander.Models;

namespace DockCommander.Services;

public static class TileStore
{
    static TileStore()
    {
        try
        {
            var newDir = DataDir;
            foreach (string legacyName in new[] { "AltSpace", "W10TileLauncher" })
            {
                var oldDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    legacyName);

                if (string.Equals(oldDir, newDir, StringComparison.OrdinalIgnoreCase) || !Directory.Exists(oldDir))
                {
                    continue;
                }

                Directory.CreateDirectory(newDir);
                foreach (var name in new[] { "tiles.json", "settings.json" })
                {
                    var source = Path.Combine(oldDir, name);
                    var target = Path.Combine(newDir, name);
                    if (File.Exists(source) && !File.Exists(target))
                    {
                        File.Copy(source, target);
                    }
                }
            }
        }
        catch
        {
        }
    }

    public static string DataDir =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "DockCommander");

    public static string TilesPath => Path.Combine(DataDir, "tiles.json");

    public static List<TileData> Load()
    {
        try
        {
            if (File.Exists(TilesPath))
            {
                var json = File.ReadAllText(TilesPath);
                return JsonSerializer.Deserialize<List<TileData>>(json) ?? new List<TileData>();
            }
        }
        catch
        {
        }

        return new List<TileData>();
    }

    public static void Save(IEnumerable<TileData> tiles)
    {
        try
        {
            Directory.CreateDirectory(DataDir);
            var json = JsonSerializer.Serialize(tiles, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(TilesPath, json);
        }
        catch
        {
        }
    }
}
