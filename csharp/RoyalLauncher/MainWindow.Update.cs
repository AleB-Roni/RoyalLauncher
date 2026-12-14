using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using RoyalLauncher.Core;

namespace RoyalLauncher
{
    /// <summary>Updates aus der App: beim Start prüfen, Knopf im Kopf, herunterladen, ersetzen, neu starten.</summary>
    public partial class MainWindow
    {
        Updater _updater;
        UpdateInfo _update;
        bool _updating;

        void InitUpdates()
        {
            _updater = new Updater(_settings);
            BtnUpdate.Click += async (s, e) => await InstallUpdate();
        }

        /// <summary>Im Hintergrund prüfen; still = keine Meldung, wenn nichts gefunden wurde oder etwas schiefging.</summary>
        async Task CheckForUpdates(bool silent)
        {
            try
            {
                if (!silent) SetStatus("Suche nach Updates …");
                _update = await _updater.CheckAsync();
                if (_update == null)
                {
                    BtnUpdate.Visibility = Visibility.Collapsed;
                    if (!silent) { SetStatus($"RoyalLauncher {Version} ist aktuell."); Toast($"RoyalLauncher {Version} ist aktuell"); }
                    return;
                }
                TxtUpdate.Text = "Update " + _update.Version.ToString(3);
                BtnUpdate.Visibility = Visibility.Visible;
                SetStatus($"Neue Version {_update.Version.ToString(3)} verfügbar – Klick auf „Update“ installiert sie.");
                if (!silent) await InstallUpdate();
                else Toast($"Neue Version {_update.Version.ToString(3)} verfügbar");
            }
            catch (Exception ex)
            {
                Log.Write("Update-Prüfung: " + Log.Inner(ex));
                if (!silent) ShowError("Nach Updates suchen fehlgeschlagen:\n\n" + Log.Inner(ex));
            }
        }

        async Task InstallUpdate()
        {
            if (_update == null || _updating) return;
            var notes = (_update.Notes ?? "").Trim();
            if (notes.Length > 900) notes = notes.Substring(0, 900) + " …";
            var msg = $"RoyalLauncher {_update.Version.ToString(3)} ist verfügbar (installiert: {Version}).\n\n" +
                      (notes != "" ? notes + "\n\n" : "") +
                      "Jetzt herunterladen und installieren? RoyalLauncher startet danach neu." +
                      (_sessions.Count > 0 ? $"\n\nAchtung: {_sessions.Count} laufende Sitzung(en) werden dabei getrennt." : "");
            if (MessageBox.Show(this, msg, "RoyalLauncher – Update", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            if (!Updater.AppDirWritable())
            {
                ShowError("Der Programmordner ist schreibgeschützt – RoyalLauncher kann sich dort nicht selbst aktualisieren.\n\n" +
                          "Bitte das neue ZIP manuell entpacken oder RoyalLauncher in einen eigenen Ordner (z. B. Dokumente\\RoyalLauncher) legen.");
                return;
            }
            _updating = true;
            BtnUpdate.IsEnabled = false;
            SetBusy(true, $"Lade Update {_update.Version.ToString(3)} …");
            try
            {
                var progress = new Progress<int>(p => SetStatus($"Lade Update {_update.Version.ToString(3)} … {p} %"));
                var dir = await _updater.DownloadAsync(_update, progress, CancellationToken.None);
                SetStatus("Installiere Update – RoyalLauncher startet gleich neu …");
                Updater.StartInstaller(dir);
                HideFlyouts(true);
                CloseAllSessions();
                Close();
                // Prozess vollständig beenden – sonst wartet das Update-Skript auf noch laufende Hintergrund-Threads
                Application.Current.Shutdown();
            }
            catch (Exception ex)
            {
                _updating = false;
                BtnUpdate.IsEnabled = true;
                ShowError("Das Update konnte nicht installiert werden:\n\n" + Log.Inner(ex));
            }
            finally { SetBusy(false); }
        }
    }
}
