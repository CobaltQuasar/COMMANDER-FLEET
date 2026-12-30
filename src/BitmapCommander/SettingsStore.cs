using System;
using System.IO;
using System.Text.Json;

namespace BitmapCommander
{
    public sealed class AppSettings
    {
        public string ThemeId { get; set; } = "darkblue";
        public int ToggleHotkeyModifiers { get; set; } = 0x0001; // MOD_ALT
        public int ToggleHotkeyKey { get; set; } = 0x50;         // VK_P
        public bool StartWithWindows { get; set; }
        public int SlideshowSeconds { get; set; } = 3;
    }

    public static class SettingsStore
    {
        private static readonly string FolderPath =
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BitmapCommander");

        private static readonly string FilePath = Path.Combine(FolderPath, "settings.json");

        private static readonly string LegacyFolderPath =
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ViewCommander");

        private static readonly string LegacyFilePath = Path.Combine(LegacyFolderPath, "settings.json");

        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions { WriteIndented = true };

        public static string DataFolder => FolderPath;

        public static AppSettings Load()
        {
            MigrateLegacyData();
            AppSettings settings = new AppSettings();
            try
            {
                if (File.Exists(FilePath))
                {
                    AppSettings? loaded = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath));
                    if (loaded != null)
                    {
                        settings = loaded;
                    }
                }
            }
            catch
            {
            }

            Normalize(settings);
            return settings;
        }

        public static void Save(AppSettings settings)
        {
            try
            {
                Normalize(settings);
                Directory.CreateDirectory(FolderPath);
                File.WriteAllText(FilePath, JsonSerializer.Serialize(settings, JsonOptions));
            }
            catch
            {
            }
        }

        private static void MigrateLegacyData()
        {
            try
            {
                if (!Directory.Exists(FolderPath) && Directory.Exists(LegacyFolderPath))
                {
                    Directory.CreateDirectory(FolderPath);
                    CopyDirectory(LegacyFolderPath, FolderPath);
                }
                else if (!File.Exists(FilePath) && File.Exists(LegacyFilePath))
                {
                    Directory.CreateDirectory(FolderPath);
                    File.Copy(LegacyFilePath, FilePath, false);
                }
            }
            catch
            {
            }
        }

        private static void CopyDirectory(string source, string destination)
        {
            foreach (string file in Directory.GetFiles(source))
            {
                string target = Path.Combine(destination, Path.GetFileName(file));
                if (!File.Exists(target))
                {
                    File.Copy(file, target, false);
                }
            }

            foreach (string directory in Directory.GetDirectories(source))
            {
                string target = Path.Combine(destination, Path.GetFileName(directory));
                Directory.CreateDirectory(target);
                CopyDirectory(directory, target);
            }
        }

        private static void Normalize(AppSettings settings)
        {
            if (string.IsNullOrWhiteSpace(settings.ThemeId))
            {
                settings.ThemeId = "darkblue";
            }

            settings.SlideshowSeconds = Math.Clamp(settings.SlideshowSeconds, 1, 60);
            if (settings.ToggleHotkeyKey <= 0 || settings.ToggleHotkeyModifiers == 0)
            {
                settings.ToggleHotkeyModifiers = 0x0001;
                settings.ToggleHotkeyKey = 0x50;
            }
        }
    }
}
