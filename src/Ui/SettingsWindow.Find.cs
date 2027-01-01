using System;
using System.Collections.Generic;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using vShell.Core;

namespace vShell.Ui
{
    /// <summary>
    /// The find box at the top of the sidebar (0.38.266): type a few letters and every setting, card and page with them is listed with
    /// where it lives; a click opens that page and shows the row. Nothing is listed by hand - the first search opens every page once,
    /// unseen (ReadPages), and reads the rows the pages build themselves: a row's label (LabelTag), a card's title (HeadTag) and a row
    /// that opens another page (LinkTag). So a new setting is found as soon as it has a row. Read again when the bars, widgets, modules
    /// or plugins changed (FindSignature).
    /// </summary>
    public sealed partial class SettingsWindow
    {
        sealed class Found
        {
            public string Title = "", Hint = "", Where = "", Glyph = "";
            /// <summary>"label", "head", "link" or "page".</summary>
            public string Kind = "";
            /// <summary>The folding section it's in (a module's settings), unfolded when it's opened.</summary>
            public string Section;
            public Action Open;
            public string TitleLow, RestLow;
        }

        TextBox _findBox;
        TextBlock _findHint;
        List<Found> _found;
        string _foundFor;
        /// <summary>The pages are being read for the find box: nothing on screen changes, nothing is saved.</summary>
        bool _finding;
        /// <summary>The page the search started from (cleared: back to it), and where it was scrolled to.</summary>
        string _findBack;
        double _findBackAt;
        bool _findQuiet;
        Found _firstFound;

        static readonly string FindGlyph = char.ConvertFromUtf32(0xE721);

        FrameworkElement BuildFindBox()
        {
            var g = new Grid { Margin = new Thickness(12, 0, 12, 10) };
            _findBox = new TextBox { Padding = new Thickness(26, 5, 6, 5), FontSize = 13, ToolTip = "Find a setting (Ctrl+F)" };
            var icon = Glyph(FindGlyph, 12);
            icon.Margin = new Thickness(9, 0, 0, 0);
            icon.HorizontalAlignment = HorizontalAlignment.Left;
            icon.IsHitTestVisible = false;
            Ref(icon, TextBlock.ForegroundProperty, "vsDim");
            _findHint = Txt("Find a setting", "vsDim", 13, false);
            _findHint.Margin = new Thickness(29, 0, 0, 0);
            _findHint.IsHitTestVisible = false;
            g.Children.Add(_findBox);
            g.Children.Add(icon);
            g.Children.Add(_findHint);
            // the title row above is the window's drag area: the box must take its own clicks
            System.Windows.Shell.WindowChrome.SetIsHitTestVisibleInChrome(g, true);

            _findBox.TextChanged += delegate
            {
                _findHint.Visibility = _findBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                if (_findQuiet) return;
                try { FindChanged(); }
                catch (Exception ex) { Log.Write("Settings find: " + ex); }
            };
            _findBox.PreviewKeyDown += delegate (object s, KeyEventArgs e)
            {
                if (e.Key == Key.Escape && _findBox.Text.Length > 0) { e.Handled = true; _findBox.Text = ""; }
                else if (e.Key == Key.Enter && _firstFound != null && _page == PgFind) { e.Handled = true; OpenFound(_firstFound); }
            };
            PreviewKeyDown += delegate (object s, KeyEventArgs e)
            {
                if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) { e.Handled = true; _findBox.Focus(); _findBox.SelectAll(); }
            };
            return g;
        }

        /// <summary>Another page was opened (the sidebar, a row): the search is over.</summary>
        void LeaveFind()
        {
            if (_finding || _findBox == null || _findBox.Text.Length == 0) return;
            _findQuiet = true;
            try { _findBox.Text = ""; } finally { _findQuiet = false; }
        }

        void FindChanged()
        {
            string q = _findBox.Text.Trim();
            if (q.Length == 0)
            {
                if (_page == PgFind)
                {
                    double at = _findBackAt;
                    Navigate(_findBack ?? PgAppearance);
                    _content.ScrollToVerticalOffset(at);
                }
                return;
            }
            if (_page != PgFind) { _findBack = _page; _findBackAt = _content.VerticalOffset; }
            string sig = FindSignature();
            if (_found == null || _foundFor != sig)
            {
                Cursor old = Cursor;
                Cursor = Cursors.Wait;
                try { ReadPages(); _foundFor = sig; }
                finally { Cursor = old; }
            }
            Navigate(PgFind);
            _findBox.Focus();
        }

        /// <summary>What the list was read for: other bars, widgets, modules or plugins = read again.</summary>
        string FindSignature()
        {
            var sb = new StringBuilder();
            foreach (BarPlacement b in S.Bars)
            {
                sb.Append("b:").Append(b.Edge).Append(b.Monitor).Append(b.Zones).Append(b.FullWidth);
                if (b.Modules != null) foreach (ModuleConfig m in b.Modules) sb.Append(',').Append(m.Type);
            }
            foreach (WidgetSettings w in S.Widgets)
            {
                sb.Append("w:").Append(w.Name);
                if (w.Modules != null) foreach (ModuleConfig m in w.Modules) sb.Append(',').Append(m.Type);
            }
            foreach (PluginInfo p in PluginStore.Catalog.ToArray()) if (PluginManager.IsLoaded(p.Id)) sb.Append("p:").Append(p.Id);
            return sb.ToString();
        }

        // =================================================================
        // Reading the pages
        // =================================================================
        void ReadPages()
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var list = new List<Found>();
            var seen = new HashSet<string>();
            // everything a page's builder may change, put back afterwards
            string page = _page, lookPart = _lookPart, lookFrom = _lookFrom, notifyPart = _notifyPart, pluginId = _pluginId, pluginTab = _pluginTab,
                   pluginFrom = _pluginFrom, barTab = _barTab, widTab = _widTab;
            BarPlacement selBar = _selBar;
            WidgetSettings selWidget = _selWidget;
            var editBar = _editBar;
            var editWidget = _editWidget;
            ModuleConfig barModule = _barPane != null ? _barPane.Selected() : null, widModule = _widPane != null ? _widPane.Selected() : null;
            double at = _content.VerticalOffset;
            bool loading = _loading;
            int pages = 0;

            _finding = true;
            _loading = true;        // a control set while its page is built never counts as a change
            try
            {
                Action<string, string, string, Action> read = delegate (string where, string glyph, string title, Action open)
                {
                    try
                    {
                        long before = watch.ElapsedMilliseconds;
                        open();
                        pages++;
                        if (watch.ElapsedMilliseconds - before > 150) Log.Write("Settings find: " + where + " took " + (watch.ElapsedMilliseconds - before) + " ms to read");
                        if (title != null) AddFound(list, seen, new Found { Title = title, Where = ParentOf(where), Glyph = glyph, Kind = "page", Open = open });
                        Collect(_content.Content as DependencyObject, where, glyph, open, list, seen, null, 0);
                    }
                    catch (Exception ex) { Log.Write("Settings find: " + where + ": " + ex.Message); }
                };

                read("Appearance", LookGlyph, "Appearance", delegate { Navigate(PgAppearance); });
                // (Theme, Bar style and Widget style are galleries, not rows: their pages are listed by the Appearance page's own rows)
                foreach (string part in new[] { "colours", "background", "windows", "phone" })
                {
                    string pt = part;
                    string name = pt == "colours" ? "Colours" : pt == "background" ? "Background" : pt == "phone" ? "Your phone" : "Windows colours";
                    read("Appearance  ›  " + name, LookGlyph, null, delegate { OpenLook(pt); });
                }

                var mons = MonitorHelper.GetAll();
                read("Bars", BarGlyph, "Bars", delegate { Navigate(PgBars); });
                var typesRead = new HashSet<string>();
                foreach (BarPlacement b0 in S.Bars.ToArray())
                {
                    BarPlacement b = b0;
                    string name = "Bars  ›  " + BarShortName(S.Bars.IndexOf(b), b, mons);
                    foreach (string tab0 in new[] { "Layout", "Look" })
                    {
                        string tab = tab0;
                        read(name + "  ›  " + tab, BarGlyph, null, delegate { _barTab = tab; OpenBar(b); });
                    }
                    if (b.Modules == null) continue;
                    foreach (ModuleConfig m0 in b.Modules.ToArray())
                    {
                        ModuleConfig m = m0;
                        Action open = delegate { EditModule(b, null, m); };
                        string mod = ModuleTypes.Display(m.Type);
                        AddFound(list, seen, new Found { Title = mod, Hint = "A module on this bar", Where = name + "  ›  Modules", Glyph = IconUtil.ModuleGlyph(m.Type), Kind = "page", Open = open });
                        // a module's own settings are read once per sort of module (the first one found)
                        if (typesRead.Add("b|" + m.Type)) read(name + "  ›  " + mod, IconUtil.ModuleGlyph(m.Type), null, open);
                    }
                }

                read("Widgets", WidgetGlyph, "Widgets", delegate { Navigate(PgWidgets); });
                foreach (WidgetSettings w0 in S.Widgets.ToArray())
                {
                    WidgetSettings w = w0;
                    string name = "Widgets  ›  " + w.Name;
                    foreach (string tab0 in new[] { "General", "Layout", "Look", "Slide away" })
                    {
                        string tab = tab0;
                        read(name + "  ›  " + tab, WidgetGlyph, null, delegate { _widTab = tab; OpenWidget(w); });
                    }
                    if (w.Modules == null) continue;
                    foreach (ModuleConfig m0 in w.Modules.ToArray())
                    {
                        ModuleConfig m = m0;
                        Action open = delegate { EditModule(null, w, m); };
                        string mod = ModuleTypes.Display(m.Type);
                        AddFound(list, seen, new Found { Title = mod, Hint = "A module in this widget", Where = name + "  ›  Modules", Glyph = IconUtil.ModuleGlyph(m.Type), Kind = "page", Open = open });
                        if (typesRead.Add("w|" + m.Type)) read(name + "  ›  " + mod, IconUtil.ModuleGlyph(m.Type), null, open);
                    }
                }

                read("Desktop", "\uE7F4", "Desktop", delegate { Navigate(PgDesktop); });
                read("Startup apps", "\uE7E8", "Startup apps", delegate { Navigate(PgStartup); });

                read("Plugins", "\uE943", "Plugins", delegate { Navigate(PgHa); });
                foreach (PluginInfo info0 in PluginStore.Catalog.ToArray())
                {
                    PluginInfo info = info0;
                    if (!PluginManager.IsLoaded(info.Id)) continue;
                    AddFound(list, seen, new Found { Title = info.Name, Hint = "A plugin", Where = "Plugins", Glyph = info.Glyph, Kind = "page", Open = delegate { OpenPlugin(info.Id, null); } });
                    if (PluginManager.IntegrationsOf(info.Id).Count > 0)
                        read("Plugins  ›  " + info.Name, info.Glyph, null, delegate { OpenPlugin(info.Id, "Connection"); });
                    if (PluginManager.NotifySectionsOf(info.Id).Count > 0)
                        read("Plugins  ›  " + info.Name + "  ›  Notifications", info.Glyph, null, delegate { OpenPlugin(info.Id, "Notifications"); });
                }

                read("Notifications", "\uEA8F", "Notifications", delegate { Navigate(PgNotify); });
                string[] parts = { "cards", "Cards", "quiet", "Quiet times", "history", "History", "same", "The same thing, once", "services", "Service status",
                                   "system", "System", "weather", "Weather", "listener", "Sent to vShell" };
                for (int i = 0; i + 1 < parts.Length; i += 2)
                {
                    string part = parts[i];
                    read("Notifications  ›  " + parts[i + 1], "\uEA8F", null, delegate { OpenNotifyPart(part); });
                }

                read("System", "\uE770", "System", delegate { Navigate(PgSystem); });
                read("Updates", "\uE895", "Updates", delegate { Navigate(PgUpdates); });
                read("About", "\uE946", "About", delegate { Navigate(PgAbout); });
            }
            finally
            {
                // back to where it was
                try
                {
                    _lookPart = lookPart; _lookFrom = lookFrom; _notifyPart = notifyPart; _pluginId = pluginId; _pluginTab = pluginTab; _pluginFrom = pluginFrom;
                    _barTab = barTab; _widTab = widTab; _editBar = editBar; _editWidget = editWidget;
                    _selBar = selBar != null && S.Bars.Contains(selBar) ? selBar : (S.Bars.Count > 0 ? S.Bars[0] : null);
                    _selWidget = selWidget != null && S.Widgets.Contains(selWidget) ? selWidget : (S.Widgets.Count > 0 ? S.Widgets[0] : null);
                    LoadBar();
                    LoadWidget();
                    if (page == PgBarModules && barModule != null) EditModule(_selBar, null, barModule);
                    else if (page == PgWidgetModules && widModule != null) EditModule(null, _selWidget, widModule);
                    else Navigate(page == PgFind ? (_findBack ?? PgAppearance) : page);
                    _content.ScrollToVerticalOffset(at);
                }
                catch (Exception ex) { Log.Write("Settings find: going back: " + ex.Message); }
                _loading = loading;
                _finding = false;
                RebuildNav();
            }
            foreach (Found f in list)
            {
                f.TitleLow = f.Title.ToLowerInvariant();
                f.RestLow = (f.Hint + " " + f.Where).ToLowerInvariant();
            }
            _found = list;
            Log.Write("Settings find: " + list.Count + " settings read from " + pages + " pages in " + watch.ElapsedMilliseconds + " ms");
        }

        static string ParentOf(string where)
        {
            int at = where.LastIndexOf("  ›  ", StringComparison.Ordinal);
            return at < 0 ? "" : where.Substring(0, at);
        }

        static void AddFound(List<Found> list, HashSet<string> seen, Found f)
        {
            f.Title = (f.Title ?? "").Trim();
            if (f.Title.Length < 2) return;
            if (seen.Add(f.Kind == "page" ? "page|" + f.Title + "|" + f.Where : f.Title + "|" + f.Where)) list.Add(f);
        }

        /// <summary>A TextBlock's own words (not an (i) card's inside it).</summary>
        static string WordsOf(TextBlock t)
        {
            if (t.Inlines.Count == 0) return t.Text ?? "";
            var sb = new StringBuilder();
            foreach (Inline i in t.Inlines) { var r = i as Run; if (r != null) sb.Append(r.Text); }
            return sb.Length > 0 ? sb.ToString() : (t.Text ?? "");
        }

        /// <summary>Every tagged row under an element (the page as it was just built), hidden ones too - a folded section's rows are there.</summary>
        void Collect(DependencyObject e, string where, string glyph, Action open, List<Found> into, HashSet<string> seen, string section, int depth)
        {
            if (e == null || depth > 40) return;
            var fe = e as FrameworkElement;
            if (fe != null && fe.Tag is SectionMark) section = ((SectionMark)fe.Tag).Title;
            var tb = e as TextBlock;
            if (tb != null)
            {
                string kind = tb.Tag as string;
                if (kind != LabelTag && kind != HeadTag && kind != LinkTag) return;
                var f = new Found { Title = WordsOf(tb), Where = where, Glyph = glyph, Kind = kind, Open = open, Section = section };
                // the grey line under a label / a link's summary
                var parent = tb.Parent as Panel;
                if (parent != null && kind != HeadTag)
                {
                    int at = parent.Children.IndexOf(tb);
                    var next = at >= 0 && at + 1 < parent.Children.Count ? parent.Children[at + 1] as TextBlock : null;
                    if (next != null && next.Tag == null) f.Hint = WordsOf(next);
                }
                AddFound(into, seen, f);
                return;
            }
            if (e is Popup || e is ComboBox || e is TextBox) return;
            foreach (object c in LogicalTreeHelper.GetChildren(e))
            {
                var d = c as DependencyObject;
                if (d != null) Collect(d, where, glyph, open, into, seen, section, depth + 1);
            }
        }

        // =================================================================
        // The results
        // =================================================================
        void BuildFindPage()
        {
            StackPanel p = Page(PgFind);
            p.Children.Clear();
            _cardOf.Remove(p);
            _firstFound = null;
            string q = _findBox != null ? _findBox.Text.Trim() : "";
            string[] words = q.ToLowerInvariant().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            var hits = new List<KeyValuePair<int, Found>>();
            if (_found != null && words.Length > 0)
                foreach (Found f in _found)
                {
                    int score = Score(f, words);
                    if (score > 0) hits.Add(new KeyValuePair<int, Found>(score, f));
                }
            // best first; the same score stays in page order (List.Sort isn't stable)
            var order = new List<int>();
            for (int i = 0; i < hits.Count; i++) order.Add(i);
            order.Sort(delegate (int a, int b) { int c = hits[b].Key.CompareTo(hits[a].Key); return c != 0 ? c : a.CompareTo(b); });

            const int Max = 60;
            PageHeader(p, "Find", hits.Count == 0 ? "Nothing has \"" + q + "\" in it" : hits.Count == 1 ? "1 place" : (hits.Count > Max ? "The first " + Max + " of " : "") + hits.Count + " places");
            if (hits.Count == 0)
            {
                Place(p, Txt("Try another word, or part of one. Settings are found by their name, the line under it, and the page they are on.", "vsDim", 12.5, false));
                return;
            }
            int shown = 0;
            foreach (int i in order)
            {
                if (shown++ >= Max) break;
                Found f = hits[i].Value;
                if (_firstFound == null) _firstFound = f;
                string under = f.Where.Length > 0 ? f.Where : "Settings";
                if (f.Kind == HeadTag) under += "  ·  a group of settings";
                else if (!string.IsNullOrEmpty(f.Hint) && f.Kind != "page") under += "  ·  " + f.Hint;
                else if (f.Kind == "page" && !string.IsNullOrEmpty(f.Hint)) under += "  ·  " + f.Hint;
                LinkRow(p, f.Glyph, f.Title, under, null, delegate { OpenFound(f); });
            }
            var tip = Txt("Enter opens the first one. Esc clears the box.", "vsDim", 12, false);
            tip.Margin = new Thickness(2, 6, 0, 0);
            EndSection(p);
            p.Children.Add(tip);
        }

        /// <summary>0 = not a match. Every word must be in it; words in the name count for more than words in the line under it or the page.</summary>
        static int Score(Found f, string[] words)
        {
            int score = 0;
            foreach (string w in words)
            {
                int at = f.TitleLow.IndexOf(w, StringComparison.Ordinal);
                if (at == 0) score += 12;
                else if (at > 0) score += char.IsLetterOrDigit(f.TitleLow[at - 1]) ? 6 : 9;       // the start of a word beats the middle of one
                else if (f.RestLow.IndexOf(w, StringComparison.Ordinal) >= 0) score += 2;
                else return 0;
            }
            if (f.Kind == "page") score += 3;
            else if (f.Kind == LabelTag) score += 1;
            return score;
        }

        void OpenFound(Found f)
        {
            try
            {
                if (f.Section != null) _collapsed.Remove(f.Section);
                f.Open();              // (Navigate empties the box)
                if (f.Kind == "page") return;
                Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(delegate { Reveal(f); }));
            }
            catch (Exception ex) { Log.Write("Settings find: opening " + f.Title + ": " + ex.Message); }
        }

        /// <summary>Scroll the row into view and light it up for a moment.</summary>
        void Reveal(Found f)
        {
            TextBlock label = FindTagged(_content.Content as DependencyObject, f, 0);
            if (label == null || !label.IsVisible) return;
            // the row: the box Place put it in (its parent is the card's list of rows); a card's title has none
            FrameworkElement row = label;
            for (DependencyObject d = label; d != null && d != _content; d = LogicalTreeHelper.GetParent(d))
            {
                var b = d as Border;
                if (b != null && b.Parent is StackPanel && b.Padding.Left == 16) { row = b; break; }
            }
            row.BringIntoView(new Rect(0, -80, Math.Max(1, row.ActualWidth), row.ActualHeight + 160));
            var rowBorder = row as Border;
            if (rowBorder == null || rowBorder.Background != null && rowBorder.Background != Brushes.Transparent) return;
            Color accent = Colors.DodgerBlue;
            var ab = TryFindResource("vsAccent") as SolidColorBrush;
            if (ab != null) accent = ab.Color;
            var brush = new SolidColorBrush(Color.FromArgb(0, accent.R, accent.G, accent.B));
            rowBorder.Background = brush;
            var fade = new ColorAnimation(Color.FromArgb(90, accent.R, accent.G, accent.B), Color.FromArgb(0, accent.R, accent.G, accent.B), new Duration(TimeSpan.FromMilliseconds(1600)))
            {
                BeginTime = TimeSpan.FromMilliseconds(150)
            };
            fade.Completed += delegate { if (rowBorder.Background == brush) rowBorder.Background = null; };
            brush.BeginAnimation(SolidColorBrush.ColorProperty, fade);
        }

        static TextBlock FindTagged(DependencyObject e, Found f, int depth)
        {
            if (e == null || depth > 40) return null;
            var tb = e as TextBlock;
            if (tb != null) return f.Kind.Equals(tb.Tag) && WordsOf(tb).Trim() == f.Title ? tb : null;
            if (e is Popup || e is ComboBox || e is TextBox) return null;
            foreach (object c in LogicalTreeHelper.GetChildren(e))
            {
                var d = c as DependencyObject;
                TextBlock r = d != null ? FindTagged(d, f, depth + 1) : null;
                if (r != null) return r;
            }
            return null;
        }
    }
}
