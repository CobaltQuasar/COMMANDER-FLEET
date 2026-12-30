using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace CommanderCore
{
    /// <summary>
    /// Shared suite theme preference stored in %APPDATA%\Commander Fleet\theme.json.
    /// ThemeManager.Initialize resolves through this store (shared file wins,
    /// otherwise the suite default), ThemeManager.SetTheme writes to it, and a
    /// watcher applies changes made by other running Commander apps live.
    /// </summary>
    public static class ThemeSync
    {
        public const string DefaultThemeId = "darkblue";

        private static readonly object Gate = new object();

        private static readonly string FolderPath =
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Commander Fleet");

        private static readonly string FilePath = Path.Combine(FolderPath, "theme.json");

        private static readonly string LegacyFolderPath =
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Commander");

        private static readonly string LegacyFilePath = Path.Combine(LegacyFolderPath, "theme.json");

        private static FileSystemWatcher? _watcher;
        private static string? _lastWrittenId;
        private static DateTime _lastWrittenUtc = DateTime.MinValue;

        public static string DataFolder => FolderPath;

        public static string SharedFilePath => FilePath;

        public static string ResolveThemeId(string? fallback)
        {
            if (TryReadShared(out string sharedId))
            {
                return sharedId;
            }

            // Migrate the pre-fleet location (%APPDATA%\Commander\theme.json).
            if (TryReadFrom(LegacyFilePath, out string legacyId))
            {
                Save(legacyId);
                return legacyId;
            }

            // First run after theme sync was introduced: the suite default
            // wins over any legacy per-app ThemeId, then seeds the file.
            string chosen = IsKnown(DefaultThemeId)
                ? DefaultThemeId
                : (IsKnown(fallback) ? fallback! : DefaultThemeId);
            Save(chosen);
            return chosen;
        }

        public static void EnsureWatching()
        {
            lock (Gate)
            {
                if (_watcher != null)
                {
                    return;
                }

                try
                {
                    Directory.CreateDirectory(FolderPath);
                    _watcher = new FileSystemWatcher(FolderPath, Path.GetFileName(FilePath))
                    {
                        NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
                        EnableRaisingEvents = true
                    };
                    _watcher.Changed += OnThemeFileChanged;
                    _watcher.Created += OnThemeFileChanged;
                    _watcher.Renamed += OnThemeFileRenamed;
                }
                catch
                {
                    _watcher = null;
                }
            }
        }

        public static void Save(string themeId)
        {
            if (!IsKnown(themeId))
            {
                return;
            }

            lock (Gate)
            {
                try
                {
                    Directory.CreateDirectory(FolderPath);
                    var data = new SharedThemeFile { ThemeId = themeId };
                    string json = JsonSerializer.Serialize(data, new JsonSerializerOptions { WriteIndented = true });
                    string tempPath = FilePath + ".tmp-" + Guid.NewGuid().ToString("N");
                    File.WriteAllText(tempPath, json, new UTF8Encoding(false));
                    File.Move(tempPath, FilePath, true);
                    _lastWrittenId = themeId;
                    _lastWrittenUtc = DateTime.UtcNow;
                }
                catch
                {
                }
            }
        }

        private static void OnThemeFileChanged(object sender, FileSystemEventArgs e)
        {
            QueueApplyFromFile();
        }

        private static void OnThemeFileRenamed(object sender, RenamedEventArgs e)
        {
            QueueApplyFromFile();
        }

        private static void QueueApplyFromFile()
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(200).ConfigureAwait(false);
                    TryApplyFromFile();
                }
                catch
                {
                }
            });
        }

        private static void TryApplyFromFile()
        {
            string? readId = null;
            for (int attempt = 0; attempt < 5; attempt++)
            {
                if (TryReadShared(out string id))
                {
                    readId = id;
                    break;
                }

                Thread.Sleep(75);
            }

            if (readId == null)
            {
                return;
            }

            lock (Gate)
            {
                // Ignore our own write echoing back through the watcher.
                if (readId == _lastWrittenId &&
                    DateTime.UtcNow - _lastWrittenUtc < TimeSpan.FromSeconds(2))
                {
                    return;
                }
            }

            Application? app = Application.Current;
            if (app == null)
            {
                ThemeManager.SetThemeFromSync(readId);
                return;
            }

            app.Dispatcher.BeginInvoke(new Action(() => ThemeManager.SetThemeFromSync(readId)));
        }

        private static bool TryReadShared(out string id)
        {
            return TryReadFrom(FilePath, out id);
        }

        private static bool TryReadFrom(string path, out string id)
        {
            id = string.Empty;
            try
            {
                if (!File.Exists(path))
                {
                    return false;
                }

                SharedThemeFile? data =
                    JsonSerializer.Deserialize<SharedThemeFile>(File.ReadAllText(path));
                if (data == null || !IsKnown(data.ThemeId))
                {
                    return false;
                }

                id = data.ThemeId;
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static bool IsKnown(string? themeId)
        {
            return !string.IsNullOrWhiteSpace(themeId) &&
                   ThemePalette.All.Any(palette => palette.Id == themeId);
        }

        private sealed class SharedThemeFile
        {
            public string ThemeId { get; set; } = DefaultThemeId;
        }
    }
}
