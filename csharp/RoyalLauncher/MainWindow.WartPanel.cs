using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RoyalLauncher.Core;
using RoyalLauncher.Sessions;

namespace RoyalLauncher
{
    /// <summary>
    /// Wartungs-Panel neben der Sitzung: zeigt die Prüfpunkte des Geräts aus der laufenden Wartung (Wartungsfenster)
    /// und gleicht jede Eingabe sofort mit dem Wartungstool ab. „Fertig &amp; weiter“ öffnet die Verbindung des nächsten Geräts.
    /// </summary>
    public partial class MainWindow
    {
        JObject _wstate;                 // letzter Stand der laufenden Wartung (vom Wartungstool)
        bool _wartPanelOn;
        RdpSession _wartCloseAfter;      // diese Sitzung schließen, sobald die nächste offen ist
        WartLink _pendingWart;           // Gerät für die Sitzung, die gerade geöffnet wird

        Grid _wpRoot;
        ComboBox _wpDev;
        TextBlock _wpHead, _wpStats, _wpNext, _wpHint;
        StackPanel _wpFields;
        TextBox _wpNote;
        CheckBox _wpDone, _wpCloseOld;
        Button _wpGo, _wpSkip;
        string _wpSig = "", _wpListSig = "";
        int _wpIdx = -1;
        bool _wpUpdating;
        readonly Dictionary<string, Action<JObject>> _wpUpdate = new Dictionary<string, Action<JObject>>();

        WartLink TakePendingWart() { var w = _pendingWart; _pendingWart = null; return w; }

        static WartLink WartFromMessage(JObject m)
        {
            var sid = (string)m["sid"];
            if (string.IsNullOrEmpty(sid) || m["dev"] == null) return null;
            return new WartLink { Sid = sid, Dev = (int?)m["dev"] ?? -1, Name = (string)m["devName"] ?? "" };
        }

        void AfterSessionOpened(RdpSession s)
        {
            if (s.Wart != null)
            {
                _wartPanelOn = true;
                var old = _wartCloseAfter;
                _wartCloseAfter = null;
                if (old != null && old != s && _sessions.Contains(old)) CloseSession(old);
            }
            UpdateWartPanel();
        }

        void OnWartState(JObject st)
        {
            _wstate = st != null && st["sid"]?.Type == JTokenType.String ? st : null;
            UpdateWartPanel();
        }

        void ToggleWartPanel()
        {
            _wartPanelOn = !_wartPanelOn;
            if (_wartPanelOn && _wstate == null) _wartung?.Post(new JObject { ["event"] = "wpull" }.ToString(Formatting.None));
            UpdateWartPanel();
        }

        void SendWart(JObject ev)
        {
            if (_wartung == null || _wstate == null) return;
            ev["sid"] = (string)_wstate["sid"];
            _wartung.Post(ev.ToString(Formatting.None));
        }

        JArray WartDevices => _wstate?["devices"] as JArray ?? new JArray();

        /// <summary>Welches Gerät gehört zur Sitzung? Verknüpfung vom Öffnen, sonst Royal-Verbindung bzw. Host.</summary>
        int ResolveWartDev(RdpSession s)
        {
            var devs = WartDevices;
            var sid = (string)_wstate?["sid"];
            if (s.Wart != null && s.Wart.Sid == sid)
            {
                if (s.Wart.Dev >= 0 && s.Wart.Dev < devs.Count && (string)devs[s.Wart.Dev]["name"] == s.Wart.Name) return s.Wart.Dev;
                for (int i = 0; i < devs.Count; i++)
                    if ((string)devs[i]["name"] == s.Wart.Name) { s.Wart.Dev = i; return i; }
            }
            var ck = ConnKey(s.Conn);
            var hk = HostKey(s.Kind == "Web" ? s.Url : s.Conn.Host);
            for (int i = 0; i < devs.Count; i++)
            {
                var d = devs[i];
                if ((string)d["key"] == ck || (hk != "" && (HostKey((string)d["rdp"]) == hk || HostKey((string)d["link"]) == hk)))
                {
                    s.Wart = new WartLink { Sid = sid, Dev = i, Name = (string)d["name"] };
                    return i;
                }
            }
            return -1;
        }

        void UpdateWartPanel()
        {
            bool run = _wartung != null && _wstate != null && WartDevices.Count > 0;
            BtnSessWart.Visibility = run ? Visibility.Visible : Visibility.Collapsed;
            if (_wartPanelOn) BtnSessWart.SetResourceReference(BackgroundProperty, "AccentLight"); else BtnSessWart.ClearValue(BackgroundProperty);
            var s = _active;
            if (!run || s == null || !_wartPanelOn) { WartHost.Visibility = Visibility.Collapsed; return; }
            if (_wpRoot == null) BuildWartPanel();
            if (WartHost.Child != _wpRoot) WartHost.Child = _wpRoot;
            WartHost.Visibility = Visibility.Visible;

            var devs = WartDevices;
            _wpHead.Text = $"{_wstate["typeLabel"]} · {_wstate["cust"]}";
            // Geräteliste (Auswahl)
            var listSig = string.Join("|", devs.Select(d => $"{d["name"]}#{d["done"]}"));
            _wpUpdating = true;
            if (listSig != _wpListSig)
            {
                _wpListSig = listSig;
                _wpDev.Items.Clear();
                foreach (var d in devs) _wpDev.Items.Add(((bool?)d["done"] == true ? "✓ " : "") + (string)d["name"]);
            }
            int idx = ResolveWartDev(s);
            _wpDev.SelectedIndex = idx;
            _wpUpdating = false;

            if (idx < 0)
            {
                _wpIdx = -1; _wpSig = "";
                _wpFields.Children.Clear();
                _wpUpdate.Clear();
                _wpHint.Visibility = Visibility.Visible;
                _wpStats.Text = "";
                _wpNote.IsEnabled = _wpDone.IsEnabled = false;
                UpdateWartNext(-1);
                return;
            }
            _wpHint.Visibility = Visibility.Collapsed;
            _wpNote.IsEnabled = _wpDone.IsEnabled = true;
            var dev = (JObject)devs[idx];
            var sig = (string)_wstate["sid"] + "#" + idx + "#" + string.Join("|", AllFields(dev).Select(f => $"{f["p"]}:{f["name"]}:{f["type"]}"));
            if (sig != _wpSig || idx != _wpIdx) { _wpSig = sig; _wpIdx = idx; BuildWartFields(dev); }
            _wpUpdating = true;
            foreach (var f in AllFields(dev))
                if (_wpUpdate.TryGetValue((string)f["p"], out var up)) up(f);
            if (!_wpNote.IsKeyboardFocusWithin && _wpNote.Text != ((string)dev["note"] ?? "")) _wpNote.Text = (string)dev["note"] ?? "";
            _wpDone.IsChecked = (bool?)dev["done"] == true;
            _wpUpdating = false;
            var st = dev["stats"];
            int err = (int?)st?["err"] ?? 0;
            _wpStats.Text = $"{st?["done"]}/{st?["total"]} Punkte erledigt" + (err > 0 ? $" · {err} Fehler" : "") + ((bool?)dev["done"] == true ? " · Gerät fertig" : "");
            UpdateWartNext(idx);
        }

        static IEnumerable<JObject> AllFields(JObject dev)
        {
            foreach (var it in dev["items"] as JArray ?? new JArray())
            {
                if (it["g"] != null) { foreach (var f in it["fields"] as JArray ?? new JArray()) yield return (JObject)f; }
                else yield return (JObject)it;
            }
        }

        // nächstes noch nicht fertiges Gerät mit Verbindung (in der Reihenfolge des Wartungstools)
        int NextWartDev(int from)
        {
            var devs = WartDevices;
            for (int k = 1; k <= devs.Count; k++)
            {
                int j = ((from < 0 ? -1 : from) + k) % devs.Count;
                if (j == from) continue;
                var d = devs[j];
                if ((bool?)d["done"] == true || d["target"] == null || d["target"].Type == JTokenType.Null) continue;
                return j;
            }
            return -1;
        }

        void UpdateWartNext(int idx)
        {
            int j = NextWartDev(idx);
            if (j < 0) { _wpNext.Text = "Keine weiteren offenen Geräte mit Verbindung."; _wpGo.IsEnabled = _wpSkip.IsEnabled = idx >= 0; return; }
            var d = WartDevices[j];
            var t = d["target"];
            _wpNext.Text = $"Nächstes: {d["name"]}  ·  {t["kind"]}";
            _wpNext.ToolTip = $"{d["name"]}\n{t["kind"]}: {t["label"]}";
            _wpGo.IsEnabled = _wpSkip.IsEnabled = true;
        }

        void WartGoNext(bool markDone)
        {
            var s = _active;
            int idx = _wpIdx;
            if (markDone && idx >= 0) SendWart(new JObject { ["event"] = "wdev", ["dev"] = idx, ["name"] = (string)WartDevices[idx]["name"], ["done"] = true });
            int j = NextWartDev(idx);
            if (j < 0) { SessionToast(markDone ? "Gerät fertig – keine weiteren offenen Geräte" : "Keine weiteren offenen Geräte mit Verbindung"); return; }
            var name = (string)WartDevices[j]["name"];
            // Ist das Gerät schon in einem Tab offen, dorthin wechseln
            var open = _sessions.FirstOrDefault(x => x.Wart != null && x.Wart.Sid == (string)_wstate["sid"] && x.Wart.Name == name && x.State != "Failed");
            if (open != null) { SelectSession(open); return; }
            _wartCloseAfter = _wpCloseOld.IsChecked == true ? s : null;
            SendWart(new JObject { ["event"] = "wopen", ["dev"] = j, ["name"] = name });
            SessionToast($"Öffne {name} …");
        }

        // ---------------------------------------------------------------- Aufbau
        TextBlock WpText(string text, double size = 12, string brush = "Text", FontWeight? weight = null)
        {
            var t = new TextBlock { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap, FontWeight = weight ?? FontWeights.Normal };
            t.SetResourceReference(TextBlock.ForegroundProperty, brush);
            return t;
        }

        void BuildWartPanel()
        {
            var root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var head = new StackPanel { Margin = new Thickness(14, 12, 14, 8) };
            var hl = new DockPanel();
            var close = new Button { Style = (Style)FindResource("Ghost"), Padding = new Thickness(6, 3, 6, 3), ToolTip = "Panel ausblenden (Knopf „Wartung“ blendet es wieder ein)" };
            close.Content = new TextBlock { Text = "\uE711", FontFamily = Ui.IconFont, FontSize = 10 };
            close.Click += (a, e) => { _wartPanelOn = false; UpdateWartPanel(); };
            DockPanel.SetDock(close, Dock.Right);
            var show = new Button { Style = (Style)FindResource("Ghost"), Padding = new Thickness(6, 3, 6, 3), ToolTip = "Gerät im Wartungsfenster zeigen" };
            show.Content = new TextBlock { Text = "\uE8A7", FontFamily = Ui.IconFont, FontSize = 11 };
            show.Click += (a, e) =>
            {
                if (_wpIdx >= 0) SendWart(new JObject { ["event"] = "wshow", ["dev"] = _wpIdx, ["name"] = (string)WartDevices[_wpIdx]["name"] });
                OpenWartung();
            };
            DockPanel.SetDock(show, Dock.Right);
            var lbl = WpText("WARTUNG", 11, "Muted", FontWeights.SemiBold);
            lbl.VerticalAlignment = VerticalAlignment.Center;
            hl.Children.Add(close); hl.Children.Add(show); hl.Children.Add(lbl);
            head.Children.Add(hl);
            _wpHead = WpText("", 12, "Muted");
            _wpHead.Margin = new Thickness(0, 2, 0, 8);
            head.Children.Add(_wpHead);
            _wpDev = new ComboBox { ToolTip = "Gerät der Wartung, das zu dieser Sitzung gehört" };
            _wpDev.SelectionChanged += (a, e) =>
            {
                if (_wpUpdating || _active == null || _wpDev.SelectedIndex < 0) return;
                var i = _wpDev.SelectedIndex;
                _active.Wart = new WartLink { Sid = (string)_wstate["sid"], Dev = i, Name = (string)WartDevices[i]["name"] };
                UpdateWartPanel();
            };
            head.Children.Add(_wpDev);
            _wpStats = WpText("", 12, "Muted");
            _wpStats.Margin = new Thickness(0, 8, 0, 0);
            head.Children.Add(_wpStats);
            root.Children.Add(head);

            var body = new StackPanel { Margin = new Thickness(14, 4, 14, 10) };
            _wpHint = WpText("Diese Sitzung ist noch keinem Gerät der Wartung zugeordnet – oben das Gerät auswählen.", 12, "Muted");
            _wpHint.Margin = new Thickness(0, 6, 0, 6);
            body.Children.Add(_wpHint);
            _wpFields = new StackPanel();
            body.Children.Add(_wpFields);
            var nl = WpText("Notiz zum Gerät", 11, "Muted", FontWeights.SemiBold);
            nl.Margin = new Thickness(0, 12, 0, 4);
            body.Children.Add(nl);
            _wpNote = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 54, VerticalContentAlignment = VerticalAlignment.Top, ToolTip = "Erscheint im Export" };
            _wpNote.TextChanged += (a, e) =>
            {
                if (_wpUpdating || _wpIdx < 0) return;
                SendWart(new JObject { ["event"] = "wdev", ["dev"] = _wpIdx, ["name"] = (string)WartDevices[_wpIdx]["name"], ["note"] = _wpNote.Text });
            };
            body.Children.Add(_wpNote);
            var sv = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = body };
            Grid.SetRow(sv, 1);
            root.Children.Add(sv);

            var foot = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(14, 10, 14, 12) };
            foot.SetResourceReference(Border.BorderBrushProperty, "Line");
            var fp = new StackPanel();
            _wpDone = new CheckBox { Content = "Gerät fertig gewartet", Margin = new Thickness(0, 0, 0, 8) };
            _wpDone.Click += (a, e) =>
            {
                if (_wpIdx < 0) return;
                SendWart(new JObject { ["event"] = "wdev", ["dev"] = _wpIdx, ["name"] = (string)WartDevices[_wpIdx]["name"], ["done"] = _wpDone.IsChecked == true });
            };
            fp.Children.Add(_wpDone);
            _wpNext = WpText("", 12, "Muted");
            _wpNext.TextTrimming = TextTrimming.CharacterEllipsis;
            _wpNext.TextWrapping = TextWrapping.NoWrap;
            _wpNext.Margin = new Thickness(0, 0, 0, 8);
            fp.Children.Add(_wpNext);
            var bp = new Grid();
            bp.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            bp.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _wpGo = new Button { Style = (Style)FindResource("Primary"), Content = "Fertig & weiter", ToolTip = "Gerät als fertig markieren und die Verbindung des nächsten offenen Geräts öffnen" };
            _wpGo.Click += (a, e) => WartGoNext(true);
            _wpSkip = new Button { Content = "Überspringen", Margin = new Thickness(8, 0, 0, 0), ToolTip = "Nächstes Gerät öffnen, ohne dieses als fertig zu markieren" };
            _wpSkip.Click += (a, e) => WartGoNext(false);
            Grid.SetColumn(_wpSkip, 1);
            bp.Children.Add(_wpGo); bp.Children.Add(_wpSkip);
            fp.Children.Add(bp);
            _wpCloseOld = new CheckBox { Content = "Aktuellen Tab dabei schließen", Margin = new Thickness(0, 10, 0, 0), IsChecked = _settings.GetBool("WartCloseOnNext", false) };
            _wpCloseOld.Click += (a, e) => { _settings.Set("WartCloseOnNext", _wpCloseOld.IsChecked == true); _settings.Save(); };
            fp.Children.Add(_wpCloseOld);
            foot.Child = fp;
            Grid.SetRow(foot, 2);
            root.Children.Add(foot);
            _wpRoot = root;
        }

        static string FieldState(JObject f)
        {
            var v = ((string)f["value"] ?? "").Trim();
            if ((string)f["type"] == "ok") return (bool?)f["ok"] == true ? "done" : v != "" ? "err" : "open";
            return v != "" ? "done" : "open";
        }

        static Brush StateBrush(string st) => ThemeManager.MakeBrush(st == "done" ? "#22C55E" : st == "err" ? "#EF4444" : "#9CA3AF");

        void BuildWartFields(JObject dev)
        {
            _wpFields.Children.Clear();
            _wpUpdate.Clear();
            int di = _wpIdx;
            var dname = (string)dev["name"];
            foreach (var it in dev["items"] as JArray ?? new JArray())
            {
                if (it["g"] != null)
                {
                    var g = WpText((string)it["g"], 11, "Accent", FontWeights.SemiBold);
                    g.Margin = new Thickness(0, 14, 0, 2);
                    _wpFields.Children.Add(g);
                    foreach (var f in it["fields"] as JArray ?? new JArray()) _wpFields.Children.Add(FieldRow((JObject)f, di, dname));
                }
                else _wpFields.Children.Add(FieldRow((JObject)it, di, dname));
            }
            if (_wpFields.Children.Count == 0) _wpFields.Children.Add(WpText("Für dieses Gerät sind keine Prüfpunkte angelegt.", 12, "Muted"));
        }

        FrameworkElement FieldRow(JObject f, int di, string dname)
        {
            var p = (string)f["p"];
            var type = (string)f["type"] ?? "text";
            var row = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
            var top = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
            var dot = new System.Windows.Shapes.Ellipse { Width = 8, Height = 8, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            top.Children.Add(dot);
            var badge = WpText(type == "ok" ? "OK" : type == "number" ? "ZAHL" : type == "slider" ? "%" : type == "manual" ? "WERT" : "TEXT", 9, "Muted", FontWeights.SemiBold);
            badge.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(badge, Dock.Right);
            top.Children.Add(badge);
            var name = WpText((string)f["name"], 12.5, "Text", FontWeights.SemiBold);
            if ((bool?)f["crit"] == true) name.Inlines.Add(new System.Windows.Documents.Run("  !") { Foreground = ThemeManager.MakeBrush("#EF4444") });
            top.Children.Add(name);
            row.Children.Add(top);

            void Send(JObject ev) { ev["event"] = "wset"; ev["dev"] = di; ev["name"] = dname; ev["p"] = p; SendWart(ev); }
            void Dot(JObject x) => dot.Fill = StateBrush(FieldState(x));

            if (type == "ok")
            {
                var g = new Grid();
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                bool isOk = false;
                var ok = new Button { Content = "✓ OK", Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 8, 0), ToolTip = "Als OK markieren", VerticalAlignment = VerticalAlignment.Top };
                var tb = new TextBox { TextWrapping = TextWrapping.Wrap, AcceptsReturn = true, ToolTip = "Bemerkung / Fehler" };
                Grid.SetColumn(tb, 1);
                g.Children.Add(ok); g.Children.Add(tb);
                void Paint()
                {
                    if (isOk) { ok.Background = ThemeManager.MakeBrush("#22C55E"); ok.Foreground = Brushes.White; ok.BorderBrush = ok.Background; }
                    else { ok.SetResourceReference(BackgroundProperty, "CardBg"); ok.SetResourceReference(ForegroundProperty, "Text"); ok.SetResourceReference(BorderBrushProperty, "Line"); }
                    tb.IsEnabled = !isOk;
                }
                ok.Click += (a, e) => { isOk = !isOk; Paint(); if (!_wpUpdating) Send(new JObject { ["ok"] = isOk }); };
                tb.TextChanged += (a, e) => { if (!_wpUpdating) Send(new JObject { ["value"] = tb.Text }); };
                _wpUpdate[p] = x =>
                {
                    isOk = (bool?)x["ok"] == true;
                    if (!tb.IsKeyboardFocusWithin && tb.Text != (string)x["value"]) tb.Text = (string)x["value"] ?? "";
                    Paint(); Dot(x);
                };
                row.Children.Add(g);
            }
            else if (type == "slider")
            {
                var g = new Grid();
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(56) });
                var sl = new Slider { Minimum = 0, Maximum = 100, TickFrequency = 10, IsSnapToTickEnabled = false, SmallChange = 1, LargeChange = 10, VerticalAlignment = VerticalAlignment.Center };
                var tb = new TextBox { Margin = new Thickness(8, 0, 0, 0), ToolTip = "Prozent (leer = nicht ausgefüllt)" };
                Grid.SetColumn(tb, 1);
                g.Children.Add(sl); g.Children.Add(tb);
                sl.ValueChanged += (a, e) =>
                {
                    if (_wpUpdating) return;
                    var v = (int)Math.Round(sl.Value);
                    _wpUpdating = true; tb.Text = v.ToString(); _wpUpdating = false;
                    Send(new JObject { ["value"] = v + "%" });
                };
                tb.TextChanged += (a, e) =>
                {
                    if (_wpUpdating) return;
                    var t = tb.Text.Trim().TrimEnd('%');
                    if (t == "") { Send(new JObject { ["value"] = "" }); return; }
                    if (!double.TryParse(t.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) return;
                    var v = (int)Math.Max(0, Math.Min(100, Math.Round(d)));
                    _wpUpdating = true; sl.Value = v; _wpUpdating = false;
                    Send(new JObject { ["value"] = v + "%" });
                };
                _wpUpdate[p] = x =>
                {
                    var t = ((string)x["value"] ?? "").Trim().TrimEnd('%');
                    double.TryParse(t.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var d);
                    if (!sl.IsKeyboardFocusWithin && !sl.IsMouseCaptureWithin) sl.Value = Math.Max(0, Math.Min(100, d));
                    if (!tb.IsKeyboardFocusWithin) tb.Text = t == "" ? "" : ((int)Math.Round(d)).ToString();
                    Dot(x);
                };
                row.Children.Add(g);
            }
            else
            {
                var tb = new TextBox { TextWrapping = TextWrapping.Wrap, AcceptsReturn = type != "number" };
                if (type == "number") tb.PreviewTextInput += (a, e) => e.Handled = e.Text.Any(ch => !char.IsDigit(ch) && ch != ',' && ch != '.' && ch != '-');
                tb.TextChanged += (a, e) => { if (!_wpUpdating) Send(new JObject { ["value"] = tb.Text }); };
                _wpUpdate[p] = x =>
                {
                    if (!tb.IsKeyboardFocusWithin && tb.Text != (string)x["value"]) tb.Text = (string)x["value"] ?? "";
                    Dot(x);
                };
                row.Children.Add(tb);
            }
            return row;
        }
    }
}
