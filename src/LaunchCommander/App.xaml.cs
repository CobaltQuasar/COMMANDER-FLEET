using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Threading;
using System.Windows;

namespace LaunchCommander
{
    public partial class App : Application
    {
        private const string MutexName = "Local\\LaunchCommander.SingleInstance";
        private const string PipeName = "LaunchCommander.Open";

        private Mutex? _mutex;

        protected override void OnStartup(StartupEventArgs e)
        {
            StartupManager.Configure("LaunchCommander", "LaunchCommander.exe");
            _mutex = new Mutex(true, MutexName, out bool createdNew);
            if (!createdNew)
            {
                SendToExistingInstance(e.Args);
                _mutex.Dispose();
                _mutex = null;
                Shutdown();
                return;
            }

            ShutdownMode = ShutdownMode.OnMainWindowClose;

            StartPipeServer();

            AppSettings settings = SettingsStore.Load();
            ThemeManager.Initialize(settings.ThemeId, 5);

            if (settings.StartWithWindows)
            {
                StartupManager.SetEnabled(true);
            }

            base.OnStartup(e);

            var mainWindow = new MainWindow();
            MainWindow = mainWindow;
            // Launch Commander lives in the tray: the window stays hidden
            // until the tray icon, Alt+L, or a second launch opens it.
        }

        private void StartPipeServer()
        {
            var thread = new Thread(() =>
            {
                while (true)
                {
                    try
                    {
                        using var server = new NamedPipeServerStream(
                            PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.None);
                        server.WaitForConnection();

                        var lines = new List<string>();
                        using (var reader = new StreamReader(server))
                        {
                            string? line;
                            while ((line = reader.ReadLine()) != null)
                            {
                                lines.Add(line);
                            }
                        }

                        Dispatcher.BeginInvoke(new Action(() =>
                        {
                            if (MainWindow is MainWindow window)
                            {
                                window.HandleExternalOpen(lines);
                            }
                        }));
                    }
                    catch
                    {
                        try
                        {
                            Thread.Sleep(150);
                        }
                        catch
                        {
                            return;
                        }
                    }
                }
            })
            {
                IsBackground = true,
                Name = "LaunchCommander.PipeServer"
            };
            thread.Start();
        }

        private static void SendToExistingInstance(string[] args)
        {
            for (int attempt = 0; attempt < 20; attempt++)
            {
                try
                {
                    using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
                    client.Connect(500);
                    using var writer = new StreamWriter(client) { AutoFlush = true };
                    if (args.Length == 0)
                    {
                        writer.WriteLine();
                    }
                    else
                    {
                        foreach (string arg in args)
                        {
                            writer.WriteLine(arg);
                        }
                    }

                    return;
                }
                catch
                {
                    Thread.Sleep(150);
                }
            }
        }

        protected override void OnExit(ExitEventArgs e)
        {
            try
            {
                _mutex?.ReleaseMutex();
            }
            catch
            {
            }

            _mutex?.Dispose();
            base.OnExit(e);
        }
    }
}
