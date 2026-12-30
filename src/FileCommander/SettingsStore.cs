using System;
using System.IO;
using System.Text.Json;

namespace FileCommander
{
    public sealed class AppSettings
    {
        public string ThemeId { get; set; } = "darkblue";
        public bool StartWithWindows { get; set; }
        public int ToggleHotkeyModifiers { get; set; } = 0x0001; // MOD_ALT
        public int ToggleHotkeyKey { get; set; } = 0x53;         // VK_S
        public bool ShowHiddenFiles { get; set; } = true;
        public bool RememberLastFolders { get; set; } = true;
        public string? LastLeftPath { get; set; }
        public string? LastRightPath { get; set; }
    }

    public static class SettingsStore
    {
        private static readonly string FolderPath =
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FileCommander");

        private static readonly string FilePath = Path.Combine(FolderPath, "settings.json");

        private static readonly string LegacyFolderPath =
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SpaceCommander");

        private static readonly string LegacyFilePath = Path.Combine(LegacyFolderPath, "settings.json");

        public static string DataFolder => FolderPath;

        public static AppSettings Load()
        {
            MigrateLegacyData();
            AppSettings settings = new();
            try
            {
                if (File.Exists(FilePath))
                {
                    string json = File.ReadAllText(FilePath);
                    AppSettings? loaded = JsonSerializer.Deserialize<AppSettings>(json);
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
                string json = JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true });
                File.WriteAllText(FilePath, json);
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
            settings.ThemeId = ThemePalette.Get(settings.ThemeId).Id;
            settings.ToggleHotkeyModifiers &= 0x0007;
            settings.ToggleHotkeyKey = settings.ToggleHotkeyKey is >= 0 and <= 0xFE ? settings.ToggleHotkeyKey : 0;

            if (!string.IsNullOrWhiteSpace(settings.LastLeftPath))
            {
                try
                {
                    settings.LastLeftPath = Path.GetFullPath(settings.LastLeftPath);
                }
                catch
                {
                    settings.LastLeftPath = null;
                }
            }

            if (!string.IsNullOrWhiteSpace(settings.LastRightPath))
            {
                try
                {
                    settings.LastRightPath = Path.GetFullPath(settings.LastRightPath);
                }
                catch
                {
                    settings.LastRightPath = null;
                }
            }
        }
    }
}
