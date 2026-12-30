using System;
using System.IO;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace RoyalLauncher.Core
{
    /// <summary>
    /// Gemeinsame Einstellungen für alle eingebetteten Edge-Fenster (Wartung, Web- und SSH-Sitzungen):
    /// gleicher Profilordner und gleiche Optionen – dann teilen sie sich einen Browser-Prozess.
    /// </summary>
    public static class WebViewSetup
    {
        static bool _loaderSet;

        public static string UserDataFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RoyalLauncher", "WebView2");

        /// <summary>WebView2Loader.dll passend zur Prozessarchitektur wählen (sonst 0x8007000B "falsches Format").</summary>
        public static void Prepare()
        {
            if (_loaderSet) return;
            _loaderSet = true;
            var arch = !Environment.Is64BitProcess ? "win-x86" : "win-x64";
            try { if (System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture == System.Runtime.InteropServices.Architecture.Arm64) arch = "win-arm64"; } catch { }
            var dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "runtimes", arch, "native");
            if (File.Exists(Path.Combine(dir, "WebView2Loader.dll")))
            {
                try { CoreWebView2Environment.SetLoaderDllFolderPath(dir); Log.Write("WebView2-Loader: " + arch); }
                catch (Exception ex) { Log.Write("WebView2-Loader nicht gesetzt: " + ex.Message); }
            }
        }

        public static CoreWebView2CreationProperties Props() => new CoreWebView2CreationProperties { UserDataFolder = UserDataFolder };

        /// <summary>Neues WebView2-Steuerelement mit den gemeinsamen Einstellungen.</summary>
        public static WebView2 Create(System.Drawing.Color background)
        {
            Prepare();
            return new WebView2 { CreationProperties = Props(), DefaultBackgroundColor = background };
        }

        /// <summary>Ordner neben der EXE (z. B. "wartung", "terminal"), wenn die erwartete Datei darin liegt.</summary>
        public static string FindDir(string name, string file)
        {
            var d = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, name);
            return File.Exists(Path.Combine(d, file)) ? d : null;
        }
    }
}
