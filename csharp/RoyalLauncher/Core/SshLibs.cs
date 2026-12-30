using System;
using System.IO;
using System.Reflection;

namespace RoyalLauncher.Core
{
    /// <summary>
    /// SSH.NET und seine Abhängigkeiten liegen im Unterordner "ssh" – nicht neben der EXE. Dort würden ihre Versionen von
    /// System.Memory, Microsoft.Extensions.Logging.Abstractions usw. die gleichnamigen Dateien der Royal-Module verdrängen.
    /// Geladen wird nur, wenn SSH.NET (oder eine Datei aus "ssh") danach fragt.
    /// </summary>
    public static class SshLibs
    {
        static readonly string Dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ssh");

        public static void Register()
        {
            AppDomain.CurrentDomain.AssemblyResolve += Resolve;
            // Version 3.2.0 hatte diese Dateien neben der EXE abgelegt – das Update kopiert nur, löscht aber nichts
            try
            {
                if (!Directory.Exists(Dir)) return;
                foreach (var f in Directory.GetFiles(Dir, "*.dll"))
                {
                    var old = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, Path.GetFileName(f));
                    if (File.Exists(old)) { try { File.Delete(old); } catch { } }
                }
            }
            catch { }
        }

        static Assembly Resolve(object sender, ResolveEventArgs args)
        {
            try
            {
                var name = new AssemblyName(args.Name).Name;
                bool mine = name == "Renci.SshNet";
                if (!mine)
                {
                    var req = args.RequestingAssembly;
                    if (req == null || req.IsDynamic) return null;
                    var loc = req.Location;
                    mine = !string.IsNullOrEmpty(loc) && string.Equals(Path.GetDirectoryName(loc)?.TrimEnd('\\'), Dir, StringComparison.OrdinalIgnoreCase);
                }
                if (!mine) return null;
                var file = Path.Combine(Dir, name + ".dll");
                return File.Exists(file) ? Assembly.LoadFrom(file) : null;
            }
            catch (Exception ex) { Log.Write("SSH-Bibliothek nicht geladen (" + args.Name + "): " + ex.Message); return null; }
        }
    }
}
