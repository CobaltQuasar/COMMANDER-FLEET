using System;
using System.IO;
using System.Text.Json;

namespace LaunchCommander
{
    public sealed class AppSettings
    {
        public string ThemeId { get; set; } = "darkblue";
        public int ToggleHotkeyModifiers { get; set; } = 0x0001; // MOD_ALT
        public int ToggleHotkeyKey { get; set; } = 0x4C;         // VK_L
        public bool StartWithWindows { get; set; }
    }

    public static class SettingsStore
    {
        private static readonly string FolderPath =
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LaunchCommander");

        private static readonly string FilePath = Path.Combine(FolderPath, "settings.json");

        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions { WriteIndented = true };

        public static string DataFolder => FolderPath;

        public static string SettingsFilePath => FilePath;

        public static AppSettings Load()
        {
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

        private static void Normalize(AppSettings settings)
        {
            if (string.IsNullOrWhiteSpace(settings.ThemeId))
            {
                settings.ThemeId = "darkblue";
            }

            if (settings.ToggleHotkeyKey <= 0 || settings.ToggleHotkeyModifiers == 0)
            {
                settings.ToggleHotkeyModifiers = 0x0001;
                settings.ToggleHotkeyKey = 0x4C;
            }
        }
    }
}
