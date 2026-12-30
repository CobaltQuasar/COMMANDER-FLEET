using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Microsoft.Win32;

namespace LaunchCommander
{
    public sealed class CommanderAppDefinition
    {
        public string Id { get; init; } = string.Empty;
        public string DisplayName { get; init; } = string.Empty;
        public string Description { get; init; } = string.Empty;
        public string ExeFileName { get; init; } = string.Empty;
        public string FolderName { get; init; } = string.Empty;
        public string HotkeyText { get; init; } = string.Empty;
        public string? RunValueName { get; init; }
        public string? OriginalFolder { get; init; }

        public string ProcessName => Path.GetFileNameWithoutExtension(ExeFileName);

        public string ExpectedRelativePath => @"dist\" + FolderName + @"\" + ExeFileName;
    }

    public sealed class AppLaunchState
    {
        public CommanderAppDefinition Definition { get; init; } = new CommanderAppDefinition();
        public string? ExePath { get; set; }
        public bool IsRunning { get; set; }
        public int? ProcessId { get; set; }
        public IntPtr MainWindowHandle { get; set; }
        public bool HasWindow => MainWindowHandle != IntPtr.Zero;
        public bool CanLaunch => ExePath != null && File.Exists(ExePath);
    }

    public static class AppCatalog
    {
        public static readonly IReadOnlyList<CommanderAppDefinition> Definitions = new List<CommanderAppDefinition>
        {
            new()
            {
                Id = "SpaceCommander",
                DisplayName = "Space Commander",
                Description = "Dual-pane file manager",
                ExeFileName = "SpaceCommander.exe",
                FolderName = "SpaceCommander",
                HotkeyText = "Alt+S",
                RunValueName = "SpaceCommander",
                OriginalFolder = "SpaceCommander"
            },
            new()
            {
                Id = "TimeCommander",
                DisplayName = "Time Commander",
                Description = "Alarms, events, calendar, clock",
                ExeFileName = "TimeCommander.exe",
                FolderName = "TimeCommander",
                HotkeyText = "Alt+T",
                RunValueName = "TimeCommander",
                OriginalFolder = "TimeCommander"
            },
            new()
            {
                Id = "GlyphCommander",
                DisplayName = "Glyph Commander",
                Description = "Tabbed text editor with syntax highlighting",
                ExeFileName = "GlyphCommander.exe",
                FolderName = "GlyphCommander",
                HotkeyText = "Alt+G",
                RunValueName = "GlyphCommander",
                OriginalFolder = "GlyphCommander"
            },
            new()
            {
                Id = "AltSpace",
                DisplayName = "AltSpace",
                Description = "Tile launcher",
                ExeFileName = "AltSpace-framework-dependent-win-x64.exe",
                FolderName = "AltSpace",
                HotkeyText = "Alt+Space",
                OriginalFolder = @"AltSpaceCommander\AltSpace"
            },
            new()
            {
                Id = "CalcCommander",
                DisplayName = "Calc Commander",
                Description = "Tray popup calculator with tape",
                ExeFileName = "CalcCommander.exe",
                FolderName = "CalcCommander",
                HotkeyText = "Alt+C",
                RunValueName = "CalcCommander",
                OriginalFolder = "CalcCommander"
            },
            new()
            {
                Id = "ClipCommander",
                DisplayName = "Clip Commander",
                Description = "Clipboard history (text + images)",
                ExeFileName = "ClipCommander.exe",
                FolderName = "ClipCommander",
                HotkeyText = "Alt+V",
                RunValueName = "ClipCommander",
                OriginalFolder = "ClipCommander"
            },
            new()
            {
                Id = "ViewCommander",
                DisplayName = "View Commander",
                Description = "Image viewer",
                ExeFileName = "ViewCommander.exe",
                FolderName = "ViewCommander",
                HotkeyText = "Alt+P",
                RunValueName = "ViewCommander"
            },
            new()
            {
                Id = "RemoteCommander",
                DisplayName = "Remote Commander",
                Description = "Front end for Windows Remote Desktop",
                ExeFileName = "RemoteCommander.exe",
                FolderName = "RemoteCommander",
                HotkeyText = "Alt+R",
                RunValueName = "RemoteCommander"
            },
            new()
            {
                Id = "KryptCommander",
                DisplayName = "Krypt Commander",
                Description = "Local encrypted notes/password vault",
                ExeFileName = "KryptCommander.exe",
                FolderName = "KryptCommander",
                HotkeyText = "Alt+X",
                RunValueName = "KryptCommander",
                OriginalFolder = "KryptCommander"
            }
        };

        public static List<AppLaunchState> GetStates()
        {
            var states = new List<AppLaunchState>();
            foreach (CommanderAppDefinition definition in Definitions)
            {
                RunningProcessInfo? running = FindRunningProcess(definition);
                string? exePath = ResolveExePath(definition, running?.Path);
                states.Add(new AppLaunchState
                {
                    Definition = definition,
                    ExePath = exePath,
                    IsRunning = running != null,
                    ProcessId = running?.ProcessId,
                    MainWindowHandle = running?.MainWindowHandle ?? IntPtr.Zero
                });
            }

            return states;
        }

        public static CommanderAppDefinition? FindDefinition(string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return null;
            }

            string wanted = text.Trim();
            foreach (CommanderAppDefinition definition in Definitions)
            {
                if (string.Equals(definition.Id, wanted, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(definition.DisplayName, wanted, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(definition.ExeFileName, wanted, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(Path.GetFileNameWithoutExtension(definition.ExeFileName), wanted, StringComparison.OrdinalIgnoreCase))
                {
                    return definition;
                }
            }

            return null;
        }

        public static string? FindDistRoot()
        {
            foreach (string ancestor in AncestorsOf(AppContext.BaseDirectory))
            {
                string candidate = Path.Combine(ancestor, "dist");
                if (Directory.Exists(candidate))
                {
                    return candidate;
                }

                if (string.Equals(Path.GetFileName(ancestor.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)),
                        "dist", StringComparison.OrdinalIgnoreCase))
                {
                    return ancestor;
                }
            }

            return null;
        }

        private static IEnumerable<string> AncestorsOf(string start)
        {
            string? current = start;
            for (int depth = 0; current != null && depth < 8; depth++)
            {
                yield return current;
                current = Directory.GetParent(current)?.FullName;
            }
        }

        private sealed class RunningProcessInfo
        {
            public int ProcessId { get; set; }
            public string? Path { get; set; }
            public IntPtr MainWindowHandle { get; set; }
        }

        private static RunningProcessInfo? FindRunningProcess(CommanderAppDefinition definition)
        {
            Process[] processes;
            try
            {
                processes = Process.GetProcessesByName(definition.ProcessName);
            }
            catch
            {
                return null;
            }

            try
            {
                foreach (Process process in processes)
                {
                    try
                    {
                        if (process.HasExited)
                        {
                            continue;
                        }

                        string? path = null;
                        try
                        {
                            path = process.MainModule?.FileName;
                        }
                        catch
                        {
                        }

                        IntPtr handle = IntPtr.Zero;
                        try
                        {
                            handle = process.MainWindowHandle;
                        }
                        catch
                        {
                        }

                        return new RunningProcessInfo
                        {
                            ProcessId = process.Id,
                            Path = path,
                            MainWindowHandle = handle
                        };
                    }
                    catch
                    {
                    }
                }

                return null;
            }
            finally
            {
                foreach (Process process in processes)
                {
                    process.Dispose();
                }
            }
        }

        private static string? ResolveExePath(CommanderAppDefinition definition, string? runningPath)
        {
            var candidates = new List<string>();

            if (!string.IsNullOrWhiteSpace(runningPath))
            {
                candidates.Add(runningPath);
            }

            foreach (string ancestor in AncestorsOf(AppContext.BaseDirectory))
            {
                // Published layout: dist\<LaunchCommander>\LaunchCommander.exe
                // with siblings dist\<App>\<Exe>. Also covers dev bin folders
                // by walking up to the repo root, which contains dist\.
                candidates.Add(Path.Combine(ancestor, "dist", definition.FolderName, definition.ExeFileName));
                candidates.Add(Path.Combine(ancestor, definition.FolderName, definition.ExeFileName));
                candidates.Add(Path.Combine(ancestor, definition.ExeFileName));

                // Original per-app archive layout next to the repo folder:
                // <archive>\<OriginalFolder>\dist\<Exe>.
                if (!string.IsNullOrEmpty(definition.OriginalFolder) &&
                    Directory.Exists(Path.Combine(ancestor, "src")))
                {
                    string? parent = Directory.GetParent(ancestor)?.FullName;
                    if (parent != null)
                    {
                        candidates.Add(Path.Combine(parent, definition.OriginalFolder, "dist", definition.ExeFileName));
                    }
                }
            }

            string? runCandidate = CandidateFromRunKey(definition);
            if (!string.IsNullOrWhiteSpace(runCandidate))
            {
                candidates.Add(runCandidate);
            }

            foreach (string candidate in candidates)
            {
                try
                {
                    if (File.Exists(candidate))
                    {
                        return Path.GetFullPath(candidate);
                    }
                }
                catch
                {
                }
            }

            return !string.IsNullOrWhiteSpace(runningPath) ? runningPath : null;
        }

        private static string? CandidateFromRunKey(CommanderAppDefinition definition)
        {
            if (string.IsNullOrEmpty(definition.RunValueName))
            {
                return null;
            }

            try
            {
                using RegistryKey? key = Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Run", false);
                if (key?.GetValue(definition.RunValueName) is not string command ||
                    string.IsNullOrWhiteSpace(command))
                {
                    return null;
                }

                command = command.Trim();
                if (command.StartsWith("\"", StringComparison.Ordinal))
                {
                    int closeQuote = command.IndexOf('"', 1);
                    return closeQuote > 1 ? command[1..closeQuote] : null;
                }

                int space = command.IndexOf(' ');
                string path = space > 0 ? command[..space] : command;
                return path.Trim('"');
            }
            catch
            {
                return null;
            }
        }
    }
}
