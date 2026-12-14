using System;
using System.IO;
using System.Text;

namespace RoyalLauncher.Core
{
    /// <summary>Protokoll in %TEMP%\RoyalLauncher.log (dieselbe Datei wie die PowerShell-Version). Nie Passwörter oder Dokumentinhalte schreiben.</summary>
    public static class Log
    {
        public static readonly string FilePath = Path.Combine(Path.GetTempPath(), "RoyalLauncher.log");
        static readonly object Gate = new object();

        public static void Write(string message)
        {
            try
            {
                lock (Gate)
                    File.AppendAllText(FilePath, $"{DateTime.Now:HH:mm:ss.fff}  [NET] {message}\r\n", Encoding.UTF8);
            }
            catch { }
        }

        public static string Inner(Exception ex)
        {
            while (ex?.InnerException != null) ex = ex.InnerException;
            return ex?.Message ?? "";
        }
    }
}
