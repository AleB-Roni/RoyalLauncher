using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using RoyalLauncher.Core;
using RoyalLauncher.Dialogs;
using RoyalLauncher.Royal;
using RoyalLauncher.Sessions;

namespace RoyalLauncher
{
    /// <summary>
    /// Eigene Gruppen: Verbindungen persönlich anordnen (pro Dokument, per Drag &amp; Drop), ohne das Royal-Dokument zu verändern.
    /// Gespeichert in settings.Layouts – gleiches Format wie die PowerShell-Version.
    /// </summary>
    public partial class MainWindow
    {
        const string NoneTag = "__none";
        const string DragFormat = "RoyalLauncherGroupDrag";
        GroupLayout _layout;
        string _layoutKey;
        bool _groupRebuilding, _groupSearching;
        Point _dragStart;
        TreeViewItem _dragItem, _dropTarget;

        bool CustomView => _settings.GetString("ConnView", "Royal") == "Custom";
        bool GroupsMode => _connTab && CustomView && _settings.ConnLayoutMode != "Tiles" && !(ChkAllDocs.IsChecked == true && _docs.Count > 1);

        void InitGroups()
        {
            BtnViewRoyal.Click += (s, e) => SetConnView("Royal");
            BtnViewGroups.Click += (s, e) => SetConnView("Custom");
            BtnNewGroup.Click += (s, e) => NewGroup(null);
            BtnImportFolders.Click += (s, e) => ImportRoyalFolders();
            TreeGroups.SelectedItemChanged += (s, e) => UpdateDetail();
            TreeGroups.MouseDoubleClick += (s, e) =>
            {
                if (Ui.FindAncestor<TreeViewItem>(e.OriginalSource)?.Tag is ConnEntry) { e.Handled = true; ConnectSelected(false); }
            };
            TreeGroups.ContextMenu = new ContextMenu();
            TreeGroups.ContextMenuOpening += (s, e) => TreeGroups.ContextMenu = BuildGroupMenu(Ui.FindAncestor<TreeViewItem>(e.OriginalSource));
            TreeGroups.PreviewMouseRightButtonDown += (s, e) => { var ti = Ui.FindAncestor<TreeViewItem>(e.OriginalSource); if (ti != null) ti.IsSelected = true; };
            TreeGroups.AddHandler(TreeViewItem.ExpandedEvent, new RoutedEventHandler(OnGroupExpandChanged));
            TreeGroups.AddHandler(TreeViewItem.CollapsedEvent, new RoutedEventHandler(OnGroupExpandChanged));

            // Drag & Drop
            TreeGroups.PreviewMouseLeftButtonDown += (s, e) =>
            {
                _dragStart = e.GetPosition(TreeGroups);
                _dragItem = Ui.FindAncestor<ToggleButton>(e.OriginalSource) != null ? null : Ui.FindAncestor<TreeViewItem>(e.OriginalSource);
            };
            TreeGroups.PreviewMouseMove += (s, e) =>
            {
                if (_dragItem == null || e.LeftButton != MouseButtonState.Pressed) return;
                var d = e.GetPosition(TreeGroups) - _dragStart;
                if (Math.Abs(d.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(d.Y) < SystemParameters.MinimumVerticalDragDistance) return;
                string payload = _dragItem.Tag is ConnEntry c ? "conn:" + c.Id : _dragItem.Tag is GroupModel g ? "group:" + g.Id : null;
                _dragItem = null;
                if (payload == null) return;
                DragDrop.DoDragDrop(TreeGroups, new DataObject(DragFormat, payload), DragDropEffects.Move);
                SetDropTarget(null);
            };
            TreeGroups.DragOver += (s, e) =>
            {
                e.Effects = e.Data.GetDataPresent(DragFormat) ? DragDropEffects.Move : DragDropEffects.None;
                SetDropTarget(e.Effects == DragDropEffects.None ? null : Ui.FindAncestor<TreeViewItem>(e.OriginalSource));
                e.Handled = true;
            };
            TreeGroups.DragLeave += (s, e) => SetDropTarget(null);
            TreeGroups.Drop += (s, e) =>
            {
                SetDropTarget(null);
                if (e.Data.GetData(DragFormat) is string payload) DropOn(payload, Ui.FindAncestor<TreeViewItem>(e.OriginalSource));
                e.Handled = true;
            };
        }

        GroupLayout Layout()
        {
            var key = _doc?.Key ?? "";
            if (_layout == null || _layoutKey != key) { _layout = GroupLayout.Load(_settings, key); _layoutKey = key; }
            return _layout;
        }

        void SaveLayout()
        {
            if (_doc == null) return;
            Layout().Save(_settings, _doc.Name);
        }

        void SetConnView(string view)
        {
            _settings.Set("ConnView", view);
            if (view == "Custom" && _settings.ConnLayoutMode == "Tiles") _settings.ConnLayoutMode = "List";
            _settings.Save();
            if (!_connTab) SetTab(true); else UpdateLayoutMode();
        }

        void SetDropTarget(TreeViewItem ti)
        {
            if (_dropTarget == ti) return;
            if (_dropTarget != null) _dropTarget.ClearValue(Control.BackgroundProperty);
            _dropTarget = ti;
            if (ti != null) ti.SetResourceReference(Control.BackgroundProperty, "AccentLight");
        }

        // ---------------------------------------------------------------- Baum
        TreeViewItem GroupNode(GroupModel g, int count)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            var ic = new TextBlock { Text = g == null ? "" : "", FontFamily = Ui.IconFont, FontSize = 14, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            ic.SetResourceReference(TextBlock.ForegroundProperty, g == null ? "Muted" : "Accent");
            var name = new TextBlock { Text = g?.Name ?? "Nicht zugeordnet", FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
            if (g == null) name.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            var cnt = new TextBlock { Text = count.ToString(), FontSize = 11.5, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            cnt.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            sp.Children.Add(ic); sp.Children.Add(name); sp.Children.Add(cnt);
            return new TreeViewItem { Header = sp, Tag = (object)g ?? NoneTag, Padding = new Thickness(3, 4, 3, 4) };
        }

        static TreeViewItem ConnLeaf(ConnEntry c)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            var box = new Border { Width = 24, Height = 22, CornerRadius = new CornerRadius(6), Background = c.IconBg, Margin = new Thickness(0, 0, 8, 0) };
            box.Child = new TextBlock { Text = c.IconGlyph, FontFamily = Ui.IconFont, FontSize = 12, Foreground = c.IconBrush, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            sp.Children.Add(box);
            sp.Children.Add(new TextBlock { Text = c.Name, VerticalAlignment = VerticalAlignment.Center });
            if (c.IsFav) sp.Children.Add(new TextBlock { Text = "", FontFamily = Ui.IconFont, FontSize = 10, Foreground = ThemeManager.MakeBrush("#F59E0B"), Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
            var host = new TextBlock { Text = c.Host, FontSize = 11.5, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            host.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            sp.Children.Add(host);
            return new TreeViewItem { Header = sp, Tag = c, ToolTip = $"{c.Name}\n{c.Host}\n{c.Path}" };
        }

        void BuildGroupTree(List<ConnEntry> filtered, bool searching)
        {
            var layout = Layout();
            var selTag = (TreeGroups.SelectedItem as TreeViewItem)?.Tag;
            string selKey = selTag is ConnEntry sc ? "c:" + sc.Id : selTag is GroupModel sg ? "g:" + sg.Id : selTag as string;
            var byId = new Dictionary<string, ConnEntry>();
            foreach (var c in filtered) if (!string.IsNullOrEmpty(c.Id) && !byId.ContainsKey(c.Id)) byId[c.Id] = c;
            _groupRebuilding = true;
            _groupSearching = searching;
            TreeViewItem select = null;
            try
            {
                TreeGroups.Items.Clear();
                void Add(GroupModel g, ItemCollection parent)
                {
                    int cnt = g.AllConnIds().Count(byId.ContainsKey);
                    if (searching && cnt == 0) return;
                    var node = GroupNode(g, cnt);
                    node.IsExpanded = searching || g.Expanded;
                    parent.Add(node);
                    if (selKey == "g:" + g.Id) select = node;
                    foreach (var sub in g.Groups) Add(sub, node.Items);
                    foreach (var id in g.Items)
                        if (byId.TryGetValue(id, out var c)) { var leaf = ConnLeaf(c); node.Items.Add(leaf); if (selKey == "c:" + id) select = leaf; }
                }
                foreach (var g in layout.Groups) Add(g, TreeGroups.Items);
                var grouped = layout.GroupedIds();
                var rest = filtered.Where(c => !grouped.Contains(c.Id)).ToList();
                if (rest.Count > 0 || !searching)
                {
                    var none = GroupNode(null, rest.Count);
                    none.IsExpanded = searching || layout.Groups.Count == 0;
                    foreach (var c in rest) { var leaf = ConnLeaf(c); none.Items.Add(leaf); if (selKey == "c:" + c.Id) select = leaf; }
                    TreeGroups.Items.Add(none);
                    if (selKey == NoneTag) select = none;
                }
                if (select != null) select.IsSelected = true;
            }
            finally { _groupRebuilding = false; }
        }

        void OnGroupExpandChanged(object sender, RoutedEventArgs e)
        {
            if (_groupRebuilding || _groupSearching) return;
            if (e.OriginalSource is TreeViewItem ti && ti.Tag is GroupModel g && g.Expanded != ti.IsExpanded) { g.Expanded = ti.IsExpanded; SaveLayout(); }
        }

        void RefreshGroups(object reselect = null)
        {
            SaveLayout();
            ApplyFilter();
            if (reselect == null) return;
            foreach (var ti in AllTreeItems(TreeGroups.Items))
                if (Equals(ti.Tag, reselect) || (ti.Tag is ConnEntry c && reselect is ConnEntry r && c.Id == r.Id)) { ti.IsSelected = true; ti.BringIntoView(); break; }
        }

        static IEnumerable<TreeViewItem> AllTreeItems(ItemCollection items)
        {
            foreach (var o in items.OfType<TreeViewItem>())
            {
                yield return o;
                foreach (var x in AllTreeItems(o.Items)) yield return x;
            }
        }

        // ---------------------------------------------------------------- Verschieben
        GroupModel TargetGroup(TreeViewItem target)
        {
            if (target == null || Equals(target.Tag, NoneTag)) return null;
            if (target.Tag is GroupModel g) return g;
            if (target.Tag is ConnEntry c) return Layout().GroupOfConn(c.Id);
            return null;
        }

        void DropOn(string payload, TreeViewItem target)
        {
            var layout = Layout();
            if (payload.StartsWith("conn:"))
            {
                var id = payload.Substring(5);
                var conn = _doc?.Conns.FirstOrDefault(c => c.Id == id);
                MoveConnTo(id, TargetGroup(target), target?.Tag as ConnEntry);
                RefreshGroups(conn);
            }
            else if (payload.StartsWith("group:"))
            {
                var g = layout.Find(payload.Substring(6));
                if (g == null) return;
                var dest = target == null || Equals(target.Tag, NoneTag) ? null : TargetGroup(target);
                if (dest == g || (dest != null && g.Descendants().Contains(dest))) { Toast("Eine Gruppe kann nicht in sich selbst verschoben werden"); return; }
                layout.ContainerOf(g)?.Remove(g);
                (dest?.Groups ?? layout.Groups).Add(g);
                if (dest != null) dest.Expanded = true;
                RefreshGroups(g);
            }
        }

        void MoveConnTo(string connId, GroupModel dest, ConnEntry before = null)
        {
            var layout = Layout();
            layout.RemoveConn(connId);
            if (dest == null) return;
            int idx = before != null && before.Id != connId ? dest.Items.IndexOf(before.Id) : -1;
            if (idx >= 0) dest.Items.Insert(idx, connId); else dest.Items.Add(connId);
            dest.Expanded = true;
        }

        // ---------------------------------------------------------------- Gruppen bearbeiten
        void NewGroup(GroupModel parent)
        {
            if (_doc == null) { Toast("Zuerst ein Dokument öffnen"); return; }
            var dlg = new InputDialog(parent == null ? "Neue Gruppe" : $"Neue Untergruppe in '{parent.Name}'", "") { Owner = this };
            if (dlg.ShowDialog() != true) return;
            var g = new GroupModel { Name = dlg.Value };
            (parent?.Groups ?? Layout().Groups).Add(g);
            if (parent != null) parent.Expanded = true;
            RefreshGroups(g);
        }

        void RenameGroup(GroupModel g)
        {
            var dlg = new InputDialog("Gruppe umbenennen", g.Name) { Owner = this };
            if (dlg.ShowDialog() != true) return;
            g.Name = dlg.Value;
            RefreshGroups(g);
        }

        void DeleteGroup(GroupModel g)
        {
            int n = g.AllConnIds().Count();
            if (MessageBox.Show(this, $"Gruppe '{g.Name}' löschen?" + (n > 0 ? $"\n\nDie {n} Verbindung(en) darin werden wieder „Nicht zugeordnet“ – im Royal-Dokument ändert sich nichts." : ""),
                    "RoyalLauncher", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            Layout().ContainerOf(g)?.Remove(g);
            RefreshGroups();
        }

        void MoveGroup(GroupModel g, int dir)
        {
            var list = Layout().ContainerOf(g);
            if (list == null) return;
            int i = list.IndexOf(g), j = i + dir;
            if (j < 0 || j >= list.Count) return;
            list[i] = list[j]; list[j] = g;
            RefreshGroups(g);
        }

        void MoveConnInGroup(ConnEntry c, int dir)
        {
            var g = Layout().GroupOfConn(c.Id);
            if (g == null) return;
            int i = g.Items.IndexOf(c.Id), j = i + dir;
            if (j < 0 || j >= g.Items.Count) return;
            g.Items[i] = g.Items[j]; g.Items[j] = c.Id;
            RefreshGroups(c);
        }

        void SetAllExpanded(bool on)
        {
            foreach (var g in Layout().AllGroups()) g.Expanded = on;
            RefreshGroups();
        }

        /// <summary>Royal-TS-Ordnerstruktur als eigene Gruppen anlegen (bereits zugeordnete Verbindungen bleiben, wo sie sind).</summary>
        void ImportRoyalFolders()
        {
            if (_doc == null) { Toast("Zuerst ein Dokument öffnen"); return; }
            var layout = Layout();
            if (layout.Groups.Count > 0 && MessageBox.Show(this, "Es gibt bereits eigene Gruppen. Royal-TS-Ordner zusätzlich als Gruppen anlegen?\n(Bereits zugeordnete Verbindungen bleiben, wo sie sind.)",
                    "RoyalLauncher", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            var grouped = layout.GroupedIds();
            var byPath = new Dictionary<string, GroupModel>(StringComparer.OrdinalIgnoreCase);
            var cmp = StringComparer.CurrentCultureIgnoreCase;
            foreach (var c in _doc.Conns.OrderBy(x => x.Path, cmp).ThenBy(x => x.Name, cmp))
            {
                if (string.IsNullOrEmpty(c.Id) || grouped.Contains(c.Id)) continue;
                var parts = (c.Path ?? "").Split('\\').Where(x => x != "").ToArray();
                if (parts.Length == 0) continue;
                var list = layout.Groups; var key = ""; GroupModel g = null;
                foreach (var part in parts)
                {
                    key += "\\" + part;
                    if (!byPath.TryGetValue(key, out g)) { g = new GroupModel { Name = part, Expanded = false }; list.Add(g); byPath[key] = g; }
                    list = g.Groups;
                }
                g.Items.Add(c.Id);
            }
            RefreshGroups();
            Toast("Ordnerstruktur als eigene Gruppen übernommen – jetzt frei anpassbar");
        }

        // ---------------------------------------------------------------- Kontextmenü
        ContextMenu BuildGroupMenu(TreeViewItem ti)
        {
            var cm = new ContextMenu();
            var layout = Layout();
            if (ti?.Tag is ConnEntry c)
            {
                cm = BuildConnMenu();
                cm.Items.Add(new Separator());
                var move = new MenuItem { Header = "Verschieben nach", Icon = new TextBlock { Text = "", FontFamily = Ui.IconFont, FontSize = 13 } };
                var cur = layout.GroupOfConn(c.Id);
                foreach (var (g, path) in layout.Flat())
                {
                    var target = g;
                    var mi = ConnFlyout.NewMenuItem(path, null, () => { MoveConnTo(c.Id, target); RefreshGroups(c); }, g != cur);
                    move.Items.Add(mi);
                }
                if (move.Items.Count > 0) move.Items.Add(new Separator());
                move.Items.Add(ConnFlyout.NewMenuItem("Nicht zugeordnet", null, () => { MoveConnTo(c.Id, null); RefreshGroups(c); }, cur != null));
                move.Items.Add(ConnFlyout.NewMenuItem("Neue Gruppe …", "", () =>
                {
                    var dlg = new InputDialog("Neue Gruppe", "") { Owner = this };
                    if (dlg.ShowDialog() != true) return;
                    var g = new GroupModel { Name = dlg.Value };
                    layout.Groups.Add(g);
                    MoveConnTo(c.Id, g);
                    RefreshGroups(c);
                }));
                cm.Items.Add(move);
                cm.Items.Add(ConnFlyout.NewMenuItem("In der Gruppe nach oben", "", () => MoveConnInGroup(c, -1), cur != null));
                cm.Items.Add(ConnFlyout.NewMenuItem("In der Gruppe nach unten", "", () => MoveConnInGroup(c, 1), cur != null));
                return cm;
            }
            if (ti?.Tag is GroupModel grp)
            {
                cm.Items.Add(ConnFlyout.NewMenuItem("Neue Untergruppe …", "", () => NewGroup(grp)));
                cm.Items.Add(ConnFlyout.NewMenuItem("Umbenennen …", "", () => RenameGroup(grp)));
                cm.Items.Add(ConnFlyout.NewMenuItem("Nach oben", "", () => MoveGroup(grp, -1)));
                cm.Items.Add(ConnFlyout.NewMenuItem("Nach unten", "", () => MoveGroup(grp, 1)));
                cm.Items.Add(ConnFlyout.NewMenuItem("Auf oberste Ebene", "", () => { layout.ContainerOf(grp)?.Remove(grp); layout.Groups.Add(grp); RefreshGroups(grp); }, !layout.Groups.Contains(grp)));
                cm.Items.Add(ConnFlyout.NewMenuItem("Gruppe löschen", "", () => DeleteGroup(grp)));
                cm.Items.Add(new Separator());
            }
            cm.Items.Add(ConnFlyout.NewMenuItem("Neue Gruppe …", "", () => NewGroup(null)));
            cm.Items.Add(ConnFlyout.NewMenuItem("Royal-Ordner als Gruppen übernehmen", "", ImportRoyalFolders));
            cm.Items.Add(new Separator());
            cm.Items.Add(ConnFlyout.NewMenuItem("Alle aufklappen", "", () => SetAllExpanded(true)));
            cm.Items.Add(ConnFlyout.NewMenuItem("Alle zuklappen", "", () => SetAllExpanded(false)));
            return cm;
        }
    }
}
