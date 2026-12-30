using System;
using System.Windows;
using System.Windows.Threading;
using RoyalLauncher.Core;

namespace RoyalLauncher
{
    public partial class App : Application
    {
        public App() { SshLibs.Register(); }

        protected override void OnStartup(StartupEventArgs e)
        {
            DispatcherUnhandledException += OnUnhandled;
            AppDomain.CurrentDomain.UnhandledException += (s, a) => Log.Write("UNBEHANDELT: " + a.ExceptionObject);
            SecureFiles.CleanUp();
            base.OnStartup(e);
        }

        protected override void OnExit(ExitEventArgs e)
        {
            base.OnExit(e);
            // Hintergrund-Threads (z. B. der Royal-Module) dürfen den Prozess nicht am Leben halten
            Environment.Exit(e.ApplicationExitCode);
        }

        void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            e.Handled = true;
            Log.Write("UNBEHANDELT: " + e.Exception);
            MessageBox.Show("Unerwarteter Fehler:\n\n" + Log.Inner(e.Exception) + "\n\nDetails im Protokoll: " + Log.FilePath,
                "RoyalLauncher – Fehler", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
