using System;
using System.IO;

namespace RoyalLauncher.Core
{
    /// <summary>
    /// Arbeitsordner für Dokumente vom Royal Server: EFS-verschlüsselt, Dateien nur Millisekunden vorhanden,
    /// danach mit Nullen überschrieben und gelöscht; Reste nach einem Absturz werden beim Start entfernt.
    /// </summary>
    public static class SecureFiles
    {
        public static readonly string WorkDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RoyalLauncher", "work");
        public static bool Encrypted { get; private set; }

        public static string GetWorkDir()
        {
            Directory.CreateDirectory(WorkDir);
            if (!Encrypted)
            {
                var di = new DirectoryInfo(WorkDir);
                if ((di.Attributes & FileAttributes.Encrypted) == 0)
                {
                    try { File.Encrypt(WorkDir); } catch (Exception ex) { Log.Write("EFS nicht verfügbar: " + ex.Message); }
                    di.Refresh();
                }
                Encrypted = (di.Attributes & FileAttributes.Encrypted) != 0;
                try { di.Attributes |= FileAttributes.NotContentIndexed; } catch { }
            }
            return WorkDir;
        }

        public static string NewTempFile(string extension, byte[] bytes)
        {
            var path = Path.Combine(GetWorkDir(), Guid.NewGuid().ToString("N") + extension);
            using (var fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read))
                fs.Write(bytes, 0, bytes.Length);
            try { File.SetAttributes(path, FileAttributes.Temporary | FileAttributes.NotContentIndexed | FileAttributes.Hidden); } catch { }
            if (!Encrypted) { try { File.Encrypt(path); } catch { } }
            return path;
        }

        public static void Remove(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
            try
            {
                File.SetAttributes(path, FileAttributes.Normal);
                long left = new FileInfo(path).Length;
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.None))
                {
                    var zero = new byte[65536];
                    while (left > 0) { int n = (int)Math.Min(left, zero.Length); fs.Write(zero, 0, n); left -= n; }
                    fs.Flush(true);
                }
            }
            catch { }
            try { File.Delete(path); } catch { }
        }

        public static void CleanUp()
        {
            try
            {
                if (Directory.Exists(WorkDir))
                    foreach (var f in Directory.GetFiles(WorkDir)) Remove(f);
            }
            catch { }
        }
    }
}
