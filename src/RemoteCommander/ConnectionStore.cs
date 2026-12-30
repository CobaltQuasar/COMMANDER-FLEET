using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RemoteCommander
{
    public sealed class ConnectionProfile
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string Name { get; set; } = string.Empty;
        public string Host { get; set; } = string.Empty;
        public int Port { get; set; } = 3389;
        public string Username { get; set; } = string.Empty;
        public string Domain { get; set; } = string.Empty;
        public bool FullScreen { get; set; } = true;
        public int Width { get; set; } = 1920;
        public int Height { get; set; } = 1080;

        // 0 = remote computer, 1 = this computer, 2 = do not play
        public int AudioMode { get; set; }
        public bool RedirectClipboard { get; set; } = true;
        public bool RedirectPrinters { get; set; }
        public bool RedirectDrives { get; set; }
        public bool SmartSizing { get; set; } = true;
        public bool PromptForCredentials { get; set; }
        public bool AdminSession { get; set; }
        public string Notes { get; set; } = string.Empty;
        public DateTime? LastConnectedUtc { get; set; }

        public ConnectionProfile Clone()
        {
            return new ConnectionProfile
            {
                Id = Id,
                Name = Name,
                Host = Host,
                Port = Port,
                Username = Username,
                Domain = Domain,
                FullScreen = FullScreen,
                Width = Width,
                Height = Height,
                AudioMode = AudioMode,
                RedirectClipboard = RedirectClipboard,
                RedirectPrinters = RedirectPrinters,
                RedirectDrives = RedirectDrives,
                SmartSizing = SmartSizing,
                PromptForCredentials = PromptForCredentials,
                AdminSession = AdminSession,
                Notes = Notes,
                LastConnectedUtc = LastConnectedUtc
            };
        }

        [JsonIgnore]
        public string AddressText
        {
            get
            {
                string host = Host.Trim();
                if (host.Contains(':') && !host.StartsWith("[", StringComparison.Ordinal))
                {
                    host = "[" + host + "]";
                }

                return Port == 3389 ? host : host + ":" + Port;
            }
        }

        [JsonIgnore]
        public string DisplayText =>
            FullScreen ? "FULL SCREEN" : "WINDOWED  " + Width + " x " + Height;

        [JsonIgnore]
        public string AudioText => AudioMode switch
        {
            1 => "LOCAL AUDIO",
            2 => "NO AUDIO",
            _ => "REMOTE AUDIO"
        };
    }

    public static class ConnectionStore
    {
        private static readonly string FolderPath =
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RemoteCommander");

        private static readonly string FilePath = Path.Combine(FolderPath, "connections.json");

        public static string DataFolder => FolderPath;

        public static string RdpFolderPath => Path.Combine(FolderPath, "Connections");

        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions { WriteIndented = true };

        public static List<ConnectionProfile> Load()
        {
            var profiles = new List<ConnectionProfile>();
            try
            {
                if (File.Exists(FilePath))
                {
                    List<ConnectionProfile>? loaded =
                        JsonSerializer.Deserialize<List<ConnectionProfile>>(File.ReadAllText(FilePath));
                    if (loaded != null)
                    {
                        profiles = loaded;
                    }
                }
            }
            catch
            {
                profiles = new List<ConnectionProfile>();
            }

            foreach (ConnectionProfile profile in profiles)
            {
                Normalize(profile);
            }

            profiles.RemoveAll(p => string.IsNullOrWhiteSpace(p.Name) && string.IsNullOrWhiteSpace(p.Host));
            profiles.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            return profiles;
        }

        public static void Save(IEnumerable<ConnectionProfile> profiles)
        {
            try
            {
                Directory.CreateDirectory(FolderPath);
                var list = profiles.ToList();
                foreach (ConnectionProfile profile in list)
                {
                    Normalize(profile);
                }

                File.WriteAllText(FilePath, JsonSerializer.Serialize(list, JsonOptions));
            }
            catch
            {
            }
        }

        public static void Normalize(ConnectionProfile profile)
        {
            if (profile.Id == Guid.Empty)
            {
                profile.Id = Guid.NewGuid();
            }

            profile.Name = Clean(profile.Name);
            profile.Host = Clean(profile.Host).Trim();
            profile.Username = Clean(profile.Username).Trim();
            profile.Domain = Clean(profile.Domain).Trim();
            profile.Notes = profile.Notes?.Replace("\r\n", "\n").Replace("\r", "\n").Trim() ?? string.Empty;
            profile.Port = Math.Clamp(profile.Port, 1, 65535);
            profile.Width = Math.Clamp(profile.Width, 640, 7680);
            profile.Height = Math.Clamp(profile.Height, 480, 4320);
            profile.AudioMode = Math.Clamp(profile.AudioMode, 0, 2);
            if (string.IsNullOrWhiteSpace(profile.Name))
            {
                profile.Name = string.IsNullOrWhiteSpace(profile.Host) ? "Connection" : profile.Host;
            }
        }

        private static string Clean(string? value)
        {
            return (value ?? string.Empty).Replace("\r", " ").Replace("\n", " ");
        }

        public static string FileNameFor(ConnectionProfile profile)
        {
            string name = Clean(profile.Name).Trim();
            var builder = new StringBuilder();
            foreach (char ch in name)
            {
                builder.Append(char.IsLetterOrDigit(ch) || ch == '-' || ch == '_' ? ch : '-');
            }

            string safe = builder.ToString().Trim('-', '.');
            while (safe.Contains("--"))
            {
                safe = safe.Replace("--", "-");
            }

            if (safe.Length == 0)
            {
                safe = "Connection";
            }

            if (safe.Length > 48)
            {
                safe = safe[..48].Trim('-', '.');
            }

            string shortId = profile.Id.ToString("N")[..8].ToUpperInvariant();
            return safe + "-" + shortId + ".rdp";
        }

        public static string PathFor(ConnectionProfile profile)
        {
            return Path.Combine(RdpFolderPath, FileNameFor(profile));
        }

        public static string WriteRdpFile(ConnectionProfile profile)
        {
            Normalize(profile);
            Directory.CreateDirectory(RdpFolderPath);
            string path = PathFor(profile);
            File.WriteAllText(path, BuildRdpText(profile), new UTF8Encoding(false));
            return path;
        }

        public static string BuildRdpText(ConnectionProfile profile)
        {
            var text = new StringBuilder();
            void Line(string key, string value) => text.Append(key).AppendLine(value);

            Line("screen mode id:i:", profile.FullScreen ? "2" : "1");
            Line("use multimon:i:", "0");
            Line("session bpp:i:", "32");
            Line("compression:i:", "1");
            Line("keyboardhook:i:", "2");
            Line("audiomode:i:", profile.AudioMode.ToString());
            Line("audiocapturemode:i:", "0");
            Line("videoaccelerationmode:i:", "1");
            Line("redirectdrives:i:", profile.RedirectDrives ? "1" : "0");
            Line("redirectprinters:i:", profile.RedirectPrinters ? "1" : "0");
            Line("redirectcomport:i:", "0");
            Line("redirectsmartcards:i:", "1");
            Line("redirectclipboard:i:", profile.RedirectClipboard ? "1" : "0");
            Line("displayconnectionbar:i:", "1");
            Line("enablecredsspsupport:i:", "1");
            Line("disable wallpaper:i:", "0");
            Line("disable full window drag:i:", "1");
            Line("disable menu anims:i:", "1");
            Line("disable themes:i:", "0");
            Line("bitmapcachepersistenable:i:", "1");
            Line("full address:s:", profile.AddressText);
            Line("username:s:", Clean(profile.Username).Trim());
            Line("domain:s:", Clean(profile.Domain).Trim());
            Line("prompt for credentials:i:", profile.PromptForCredentials ? "1" : "0");
            Line("administrative session:i:", profile.AdminSession ? "1" : "0");
            Line("smart sizing:i:", profile.SmartSizing ? "1" : "0");
            Line("desktopwidth:i:", profile.Width.ToString());
            Line("desktopheight:i:", profile.Height.ToString());
            Line("authentication level:i:", "2");
            Line("remoteapplicationmode:i:", "0");
            return text.ToString();
        }

        public static bool TryParseAddress(string? text, out string host, out int port, out string error)
        {
            host = string.Empty;
            port = 3389;
            error = string.Empty;

            string value = (text ?? string.Empty).Trim();
            if (value.StartsWith("rdp://", StringComparison.OrdinalIgnoreCase))
            {
                value = value[6..];
            }

            if (string.IsNullOrWhiteSpace(value))
            {
                error = "Enter a host name or IP address.";
                return false;
            }

            if (value.Any(char.IsWhiteSpace))
            {
                error = "The address cannot contain spaces.";
                return false;
            }

            if (value.StartsWith("[", StringComparison.Ordinal))
            {
                int close = value.IndexOf(']');
                if (close < 0)
                {
                    error = "That bracketed address is not valid.";
                    return false;
                }

                host = value[..(close + 1)];
                string rest = value[(close + 1)..];
                if (rest.Length == 0)
                {
                    return true;
                }

                if (!rest.StartsWith(":", StringComparison.Ordinal) ||
                    !int.TryParse(rest[1..], out port) || port < 1 || port > 65535)
                {
                    error = "Enter a port between 1 and 65535.";
                    return false;
                }

                return true;
            }

            int firstColon = value.IndexOf(':');
            if (firstColon < 0)
            {
                host = value.Trim('.', '-');
                return host.Length > 0;
            }

            if (value.LastIndexOf(':') == firstColon &&
                int.TryParse(value[(firstColon + 1)..], out int parsedPort))
            {
                if (parsedPort < 1 || parsedPort > 65535)
                {
                    error = "Enter a port between 1 and 65535.";
                    return false;
                }

                host = value[..firstColon].Trim('.', '-');
                port = parsedPort;
                return host.Length > 0;
            }

            // Multiple colons with no brackets: treat the whole value as IPv6.
            host = value;
            return true;
        }

        public static ConnectionProfile ParseRdpFile(string path)
        {
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string rawLine in File.ReadLines(path))
            {
                string line = rawLine.Trim();
                if (string.IsNullOrEmpty(line))
                {
                    continue;
                }

                int firstColon = line.IndexOf(':');
                if (firstColon < 0)
                {
                    continue;
                }

                string key = line[..firstColon].Trim();
                string rest = line[(firstColon + 1)..];
                if (rest.Length >= 2 && rest[1] == ':')
                {
                    values[key] = rest[2..].Trim();
                }
                else
                {
                    values[key] = rest.Trim();
                }
            }

            string fullAddress = GetValue(values, "full address", "alternate full address");
            string host = fullAddress;
            int port = 3389;
            if (!string.IsNullOrWhiteSpace(fullAddress) &&
                TryParseAddress(fullAddress, out string parsedHost, out int parsedPort, out _))
            {
                host = parsedHost;
                port = parsedPort;
            }

            int width = ParseInt(GetValue(values, "desktopwidth"), 1920);
            int height = ParseInt(GetValue(values, "desktopheight"), 1080);
            bool fullScreen = ParseInt(GetValue(values, "screen mode id"), 2) == 2;

            var profile = new ConnectionProfile
            {
                Id = Guid.NewGuid(),
                Name = Path.GetFileNameWithoutExtension(path),
                Host = host,
                Port = port,
                Username = GetValue(values, "username"),
                Domain = GetValue(values, "domain"),
                FullScreen = fullScreen,
                Width = width,
                Height = height,
                AudioMode = Math.Clamp(ParseInt(GetValue(values, "audiomode"), 0), 0, 2),
                RedirectClipboard = ParseBool(GetValue(values, "redirectclipboard"), true),
                RedirectPrinters = ParseBool(GetValue(values, "redirectprinters"), false),
                RedirectDrives = ParseBool(GetValue(values, "redirectdrives"), false),
                SmartSizing = ParseBool(GetValue(values, "smart sizing"), true),
                PromptForCredentials = ParseBool(GetValue(values, "prompt for credentials"), false),
                AdminSession = ParseBool(GetValue(values, "administrative session"), false)
            };

            // A username saved as DOMAIN\user becomes partially duplicated if the
            // file also carries a separate domain; keep the values readable.
            if (string.IsNullOrEmpty(profile.Domain) &&
                profile.Username.Contains('\\', StringComparison.Ordinal))
            {
                string[] parts = profile.Username.Split('\\', 2);
                if (parts.Length == 2)
                {
                    profile.Domain = parts[0];
                    profile.Username = parts[1];
                }
            }

            Normalize(profile);
            return profile;
        }

        private static string GetValue(Dictionary<string, string> values, params string[] keys)
        {
            foreach (string key in keys)
            {
                if (values.TryGetValue(key, out string? value) && value != null)
                {
                    return value;
                }
            }

            return string.Empty;
        }

        private static int ParseInt(string text, int fallback)
        {
            return int.TryParse((text ?? string.Empty).Trim(), out int value) ? value : fallback;
        }

        private static bool ParseBool(string text, bool fallback)
        {
            if (int.TryParse((text ?? string.Empty).Trim(), out int value))
            {
                return value != 0;
            }

            if (bool.TryParse((text ?? string.Empty).Trim(), out bool boolean))
            {
                return boolean;
            }

            return fallback;
        }

        public static void DeleteRdpFile(ConnectionProfile profile)
        {
            try
            {
                string path = PathFor(profile);
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch
            {
            }
        }
    }
}
