// Verbindet Fenster.xaml mit den Funktionen aus Kern.cs.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Path = System.IO.Path;

public class Row : INotifyPropertyChanged
{
    public string Title { get; set; }
    public string Sub { get; set; }
    public string Keep { get; set; }    // was beim Löschen erhalten bleibt
    public string Note { get; set; }    // Hinweis, der Aufmerksamkeit braucht
    public string Right { get; set; }
    public string Head { get; set; }    // Überschrift über dem ersten Eintrag einer Gruppe
    public string Path { get; set; }
    public string Button { get; set; }  // Beschriftung des Knopfs in der Zeile, null = keiner
    public string Icon { get; set; }
    public double Percent { get; set; }
    public bool IsFolder { get; set; }
    public bool OfProgram;              // gehört zu einem Programm oder Spiel
    public bool Marked { get; set; }    // über „Zeigen“ gesuchte Datei
    public bool Pickable { get; set; }  // false: keine Auswahl anbieten (Dateitypen)
    public bool Enabled { get; set; }
    public long Bytes;
    public DateTime Date;
    public object Tag;
    public Action<Row> Changed;
    bool isChecked;

    public Row() { Enabled = true; Pickable = true; }

    public bool Checked
    {
        get { return isChecked; }
        set { if (isChecked == value) return; isChecked = value; Refresh(); if (Changed != null) Changed(this); }
    }

    public void SetQuiet(bool value) { isChecked = value; Refresh(); }
    public void Refresh() { if (PropertyChanged != null) PropertyChanged(this, new PropertyChangedEventArgs(null)); }
    public event PropertyChangedEventHandler PropertyChanged;
}

public class Sort
{
    public string Label;
    public Func<Row, IComparable> Key;
    public bool Down;                   // absteigend

    public static Sort[] Files()
    {
        return new[] { new Sort { Label = "Größe", Key = r => r.Bytes, Down = true }, new Sort { Label = "Name", Key = r => r.Title.ToLower() }, new Sort { Label = "Datum", Key = r => r.Date, Down = true } };
    }
}

public class Page
{
    public Sort[] Sorts;                // null = feste Reihenfolge
    public int SortBy;
    public string Title, Intro, Empty, Status = "", ScanText, ExtraText, ActText;
    public string Template = "CheckRow";
    public List<Row> Rows = new List<Row>();
    public Func<Task> Scan, Act;
    public Func<Task> Drop;             // zweite Aktion für die Auswahl
    public string DropText;
    public Func<Task> First;            // Suche beim ersten Öffnen, falls es eine andere als Scan ist
    public bool Tried;                  // beim Öffnen schon automatisch gesucht
    public Action Extra;
    public bool Scanned;
}

public partial class App
{
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    const double Orb = 290;
    readonly Window win;
    readonly Page space, junk, big, dup, auto, bin, apps, empty, history, ai;
    readonly Page[] pages;
    readonly bool admin = Machine.IsAdmin;
    Page page;                          // null = Übersicht
    string busy;                        // null = frei
    Page searching;                     // Seite, deren automatische Suche gerade läuft
    CancellationTokenSource cancel;
    TaskCompletionSource<int> answer;    // 0 = nein, 1 = ja, 2 = mittlerer Knopf

    T Get<T>(string name) where T : class { return (T)win.FindName(name); }
    Button Btn(string name) { return Get<Button>(name); }
    void Text(string name, string value) { Get<TextBlock>(name).Text = value; }
    static void Show(UIElement e, bool on) { e.Visibility = on ? Visibility.Visible : Visibility.Collapsed; }

    public App()
    {
        using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("Fenster.xaml"))
            win = (Window)XamlReader.Load(s);
        using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("Logo.ico"))
        {
            BitmapDecoder logo = BitmapDecoder.Create(s, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            win.Icon = logo.Frames[0];   // Windows sucht sich daraus die passende Größe
            Get<Image>("Logo").Source = logo.Frames.First(f => f.PixelWidth == 64);
        }

        space = new Page { Title = "Speicherplatz", Intro = "Klicke auf einen Ordner oder eine Kachel, um zu sehen, was darin liegt. Ausgewähltes kommt in den Papierkorb.",
            Empty = "Scanne ein Laufwerk oder wähle einen einzelnen Ordner.", ScanText = "Ordner wählen", ExtraText = "Dateitypen", ActText = "In den Papierkorb",
            Template = "FolderRow", Scan = PickFolder, First = ScanSystemDrive, Act = DeleteFromFolder, Extra = ToggleTypes, Sorts = Sort.Files() };
        junk = new Page { Title = "Datenmüll", Intro = "Unter jedem Punkt steht genau, was gelöscht wird und was bleibt. Gelöscht wird erst, wenn du auf „Aufräumen“ klickst und bestätigst, dann aber endgültig.",
            Template = "JunkRow", ScanText = "Analysieren", ActText = "Aufräumen", Scan = ScanJunk, Act = CleanJunk, Status = "Noch nicht analysiert." };
        big = new Page { Title = "Große Dateien", Intro = "Dateien ab 100 MB in deinen persönlichen Ordnern und auf allen weiteren Laufwerken. Ausgewähltes kommt in den Papierkorb.",
            Empty = "Starte die Suche, um die größten Platzfresser zu sehen.", ScanText = "Suchen", ExtraText = "Älter als 1 Jahr", ActText = "In den Papierkorb", Scan = ScanBig, Act = DeleteBig, Extra = ToggleOld, Sorts = Sort.Files() };
        dup = new Page { Title = "Duplikate", Intro = "Fotos, Videos, Musik, Dokumente, Archive und Installationsdateien ab 1 MB mit exakt gleichem Inhalt. Durchsucht persönliche Ordner und alle weiteren Laufwerke, ohne Programm-, Spiele- und Projektordner.",
            Empty = "Starte die Suche, um doppelte Dateien zu finden. Das kann einige Minuten dauern.", ScanText = "Suchen", ExtraText = "Kopien auswählen",
            ActText = "In den Papierkorb", Scan = ScanDup, Act = DeleteDup, Extra = SelectCopies };
        auto = new Page { Title = "Autostart", Intro = "Programme, die mit Windows starten. Ausschalten löscht nichts und lässt sich jederzeit rückgängig machen.",
            Empty = "Keine Autostart-Programme gefunden.", ScanText = "Neu laden", Scan = ScanAuto, Template = "SwitchRow",
            Sorts = new[] { new Sort { Label = "Name", Key = r => r.Title.ToLower() }, new Sort { Label = "An/Aus", Key = r => r.Checked, Down = true } } };
        bin = new Page { Title = "Papierkorb", Intro = "Wähle aus, was du zurückhaben oder endgültig löschen möchtest. Wiederhergestelltes kommt an seinen alten Ort, ohne dort etwas zu überschreiben.",
            ScanText = "Neu laden", ActText = "Wiederherstellen", DropText = "Löschen", ExtraText = "Alles löschen", Scan = ScanBinPage, Act = RestoreChosen, Drop = DeleteChosen, Extra = () => Run(DeleteAll),
            Sorts = new[] { new Sort { Label = "Gelöscht", Key = r => r.Date, Down = true }, new Sort { Label = "Größe", Key = r => r.Bytes, Down = true }, new Sort { Label = "Name", Key = r => r.Title.ToLower() } } };
        apps = new Page { Title = "Programme", Intro = "Installierte Programme. Nach dem Deinstallieren zeigt dir die App, ob Ordner übrig geblieben sind. Apps aus dem Microsoft Store stehen nur in der Windows-Liste.",
            Empty = "Keine Programme gefunden.", ScanText = "Neu laden", ExtraText = "Windows-Liste öffnen", Scan = ScanApps, Extra = () => Start("ms-settings:appsfeatures", ""), Template = "PlainRow", Sorts = Sort.Files() };
        empty = new Page { Title = "Leere Ordner", Intro = "Ordner ohne eine einzige Datei, auch nicht in Unterordnern. Durchsucht persönliche Ordner und alle weiteren Laufwerke, ohne Programm-, Spiele- und Projektordner.",
            ScanText = "Suchen", ExtraText = "Alle auswählen", ActText = "Entfernen", Scan = ScanEmpty, Act = DeleteEmpty, Extra = SelectEmpty };
        history = new Page { Title = "Verlauf", Intro = "Wie viel du freigeräumt hast und welche Ordner wachsen. Das bleibt nur auf diesem PC gespeichert.", ScanText = "Neu laden", Scan = ScanHistory, Template = "PlainRow" };
        // Tried = true: Der Check dauert lange oder kostet Geld, er startet deshalb nie von selbst.
        ai = new Page { Title = "KI-Check", ScanText = "Check starten", ExtraText = "KI wählen", ActText = "In den Papierkorb",
            Template = "JunkRow", Scan = ScanAi, Act = DeleteAi, Extra = () => Run(ChooseAi), Tried = true,
            Sorts = new[] { new Sort { Label = "Einschätzung", Key = r => (int)r.Tag * 1e15 - r.Bytes }, new Sort { Label = "Größe", Key = r => r.Bytes, Down = true }, new Sort { Label = "Name", Key = r => r.Title.ToLower() } } };
        DescribeAi();
        pages = new[] { null, space, junk, big, dup, auto, bin, apps, empty, history, ai };
        junk.Rows = Category.All().Select(c => new Row { Title = c.Name, Sub = "Wird gelöscht: " + c.Deletes, Keep = "Bleibt erhalten: " + c.Keeps, Note = Hint(c), Right = "–", Tag = c, Button = "Ansehen", Enabled = !c.NeedsAdmin || admin, Changed = OnPick })
            .ToList();
        foreach (Row r in junk.Rows) r.SetQuiet(r.Enabled && ((Category)r.Tag).Preselected);

        for (int i = 0; i < pages.Length; i++)
        {
            int n = i;
            Get<RadioButton>("Nav" + i).Checked += (s, e) => Open(n);
        }
        Btn("ScanBtn").Click += (s, e) => Run(page.Scan);
        Btn("ActBtn").Click += (s, e) => Run(page.Act);
        Btn("DropBtn").Click += (s, e) => Run(page.Drop);
        Btn("ExtraBtn").Click += (s, e) => page.Extra();
        Btn("CancelBtn").Click += (s, e) => { if (cancel != null) cancel.Cancel(); };
        Btn("QuickBtn").Click += (s, e) => { Get<RadioButton>("Nav2").IsChecked = true; Run(junk.Scan); };
        Btn("StorageBtn").Click += (s, e) => Start("ms-settings:storagesense", "");
        Btn("TaskBtn").Click += (s, e) => Start("taskmgr.exe", "");
        Btn("AdminBtn").Click += (s, e) => RestartAsAdmin();
        Btn("MinBtn").Click += (s, e) => win.WindowState = WindowState.Minimized;
        Btn("MaxBtn").Click += (s, e) => win.WindowState = win.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        Btn("CloseBtn").Click += (s, e) => win.Close();
        Btn("DialogYes").Click += (s, e) => Answer(1);
        Btn("DialogAlt").Click += (s, e) => Answer(2);
        Btn("DialogNo").Click += (s, e) => Answer(0);
        Get<PasswordBox>("DialogKey").KeyDown += (s, e) => { if (e.Key == Key.Enter) { e.Handled = true; Answer(1); } };
        Get<ListBox>("Rows").AddHandler(Button.ClickEvent, new RoutedEventHandler((s, e) =>
        {
            var b = e.OriginalSource as Button;
            if (b == null) return;
            var row = (Row)b.DataContext;
            if (row.Tag is Category) ViewCategory((Category)row.Tag);
            else if (row.Tag is InstalledProgram) Run(() => Uninstall((InstalledProgram)row.Tag));
            else if (b.Name == "OpenRow") OpenRow(row);
            else ViewFolders(Path.GetDirectoryName(row.Path), new[] { Path.GetDirectoryName(row.Path) }, row.Path);
        }));
        Btn("MapUp").Click += (s, e) => GoUp();
        Btn("CsvBtn").Click += (s, e) => ExportCsv();
        Get<Canvas>("Map").SizeChanged += (s, e) => DrawMap();
        // Zurück wie im Explorer: Rücktaste oder Zurück-Taste der Maus.
        win.PreviewKeyDown += (s, e) => { if (e.Key == Key.Back && answer == null && GoUp()) e.Handled = true; };
        win.PreviewMouseDown += (s, e) => { if (e.ChangedButton == MouseButton.XButton1 && answer == null && GoUp()) e.Handled = true; };

        // Maximierte Fenster ohne Rahmen ragen sonst über den Bildschirmrand.
        win.StateChanged += (s, e) => Get<Grid>("Root").Margin = new Thickness(win.WindowState == WindowState.Maximized ? 7 : 0);
        win.Closing += (s, e) => { if (busy != null) e.Cancel = true; };
        win.SourceInitialized += (s, e) => { int round = 2; DwmSetWindowAttribute(new WindowInteropHelper(win).Handle, 33, ref round, 4); };

        Show(Btn("AdminBtn"), !admin);
        Text("AdminText", admin ? "Läuft als Administrator." : "Einige Windows-Bereiche brauchen Administratorrechte.");
        Text("FoundText", "Finde heraus, wie viel Platz du gewinnen kannst.");
        SetUpMotion();
        win.Loaded += (s, e) => { SetUpUpdates(); SetUpReminder(); };
        RefreshDrives();
        Machine.Cpu();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (s, e) => RefreshLive();
        timer.Start();
        RefreshLive();
    }

    // Was der Reinigung im Weg steht, sonst null.
    string Hint(Category c)
    {
        if (c.NeedsAdmin && !admin) return "Geht nur, wenn du die App als Administrator startest.";
        return c.Blocked ? "Noch geöffnet. Beim Aufräumen kannst du es direkt schließen lassen." : null;
    }

    // ---------- Übersicht ----------

    void SetUpMotion()
    {
        Wave("WaveBack", 11, 0.5, 9, true);
        Wave("WaveFront", 9, 0, 6, false);
        if (!SystemParameters.ClientAreaAnimation) return;
        int i = 0;
        foreach (Ellipse e in Get<Canvas>("Blobs").Children)
        {
            var t = new TranslateTransform();
            e.RenderTransform = t;
            t.BeginAnimation(TranslateTransform.XProperty, Drift(i % 2 == 0 ? 130 : -150, 17 + 4 * i));
            t.BeginAnimation(TranslateTransform.YProperty, Drift(i % 2 == 0 ? 90 : -80, 23 + 3 * i));
            i++;
        }
    }

    static DoubleAnimation Drift(double to, double seconds)
    {
        var a = new DoubleAnimation(0, to, TimeSpan.FromSeconds(seconds)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } };
        Timeline.SetDesiredFrameRate(a, 30);
        return a;
    }

    // Eine Welle ist genau so lang wie die Kugel breit, dadurch läuft sie nahtlos durch.
    void Wave(string name, double height, double phase, double seconds, bool backwards)
    {
        var g = new StreamGeometry();
        using (StreamGeometryContext c = g.Open())
        {
            c.BeginFigure(new Point(0, Orb + 40), true, true);
            for (double x = 0; x <= Orb * 2; x += 5)
                c.LineTo(new Point(x, height * Math.Sin(2 * Math.PI * (x / Orb + phase))), false, false);
            c.LineTo(new Point(Orb * 2, Orb + 40), false, false);
        }
        var path = Get<System.Windows.Shapes.Path>(name);
        path.Data = g;
        var t = new TranslateTransform();
        path.RenderTransform = t;
        if (!SystemParameters.ClientAreaAnimation) return;
        t.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(backwards ? -Orb : 0, backwards ? 0 : -Orb, TimeSpan.FromSeconds(seconds)) { RepeatBehavior = RepeatBehavior.Forever });
    }

    void RefreshDrives()
    {
        var panel = Get<StackPanel>("Drives");
        panel.Children.Clear();
        string system = Path.GetPathRoot(Environment.SystemDirectory);
        foreach (DriveInfo d in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
        {
            double used = 100.0 * (d.TotalSize - d.TotalFreeSpace) / d.TotalSize;
            var line = new DockPanel();
            var right = new TextBlock { Text = Core.Size(d.AvailableFreeSpace) + " frei", Foreground = (Brush)win.FindResource("Muted") };
            DockPanel.SetDock(right, Dock.Right);
            line.Children.Add(right);
            line.Children.Add(new TextBlock { Text = d.Name.TrimEnd('\\') + " " + d.VolumeLabel, TextTrimming = TextTrimming.CharacterEllipsis });
            var box = new StackPanel();
            box.Children.Add(line);
            box.Children.Add(new ProgressBar { Value = used, Margin = new Thickness(0, 8, 0, 0) });
            string root = d.Name;
            var open = new Button { Style = (Style)win.FindResource("Flat"), Content = box, Margin = new Thickness(-10, 0, 0, 2), ToolTip = "Ansehen, was den Platz belegt" };
            open.Click += (s, e) => ViewFolders(root.TrimEnd('\\'), new[] { root });
            panel.Children.Add(open);
            if (!d.Name.Equals(system, StringComparison.OrdinalIgnoreCase)) continue;

            Text("OrbValue", used.ToString("0") + " %");
            Text("OrbLabel", "von " + d.Name.TrimEnd('\\') + " belegt");
            Text("FreeText", Core.Size(d.AvailableFreeSpace) + " frei");
            bool full = used > 90;
            Get<System.Windows.Shapes.Path>("WaveFront").Fill = new LinearGradientBrush(
                full ? Color.FromArgb(220, 240, 128, 92) : Color.FromArgb(210, 46, 190, 176),
                full ? Color.FromArgb(230, 130, 44, 40) : Color.FromArgb(230, 12, 72, 104), 90);
            Get<TranslateTransform>("Level").BeginAnimation(TranslateTransform.YProperty,
                new DoubleAnimation(Orb * (1 - used / 100), TimeSpan.FromSeconds(SystemParameters.ClientAreaAnimation ? 1.6 : 0)) { EasingFunction = new CubicEase() });
        }
    }

    void RefreshLive()
    {
        double cpu = Machine.Cpu();
        long used, total;
        Machine.Memory(out used, out total);
        Get<ProgressBar>("CpuBar").Value = cpu;
        Text("CpuText", cpu.ToString("0") + " %");
        Get<ProgressBar>("RamBar").Value = 100.0 * used / total;
        Text("RamText", Core.Size(used) + " von " + Core.Size(total));
    }

    // ---------- Seiten ----------

    void Open(int index)
    {
        page = pages[index];
        var home = Get<Grid>("Home");
        var list = Get<Border>("ListPage");
        Show(home, page == null);
        Show(list, page != null);
        if (page == null) RefreshDrives();
        else
        {
            Text("PageTitle", page.Title);
            Text("PageIntro", page.Intro);
            Render();
        }
        SearchOnOpen();
        if (!SystemParameters.ClientAreaAnimation) return;
        FrameworkElement shown = page == null ? (FrameworkElement)home : list;
        var t = new TranslateTransform();
        shown.RenderTransform = t;
        t.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(14, 0, TimeSpan.FromMilliseconds(260)) { EasingFunction = new CubicEase() });
        shown.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200)));
    }

    void Render()
    {
        if (page == null) return;
        SortRows();
        var rows = Get<ListBox>("Rows");
        rows.ItemTemplate = (DataTemplate)win.FindResource(page.Template);
        if (rows.ItemsSource != page.Rows) rows.ItemsSource = page.Rows;
        Text("Empty", page.Rows.Count == 0 ? page.Empty : "");
        RenderSpace();
        RenderFooter();
    }

    // Beim Umschalten eines Eintrags wird bewusst nicht neu sortiert, damit er nicht unter der Maus wegspringt.
    void SortRows()
    {
        var bar = Get<StackPanel>("SortBar");
        Show(bar, page.Sorts != null && page.Rows.Count > 1);
        if (page.Sorts == null) return;
        Sort by = page.Sorts[page.SortBy];
        page.Rows = (by.Down ? page.Rows.OrderByDescending(by.Key) : page.Rows.OrderBy(by.Key)).ThenBy(r => r.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
        bar.Children.Clear();
        bar.Children.Add(new TextBlock { Text = "Sortieren:", FontSize = 13, Foreground = (Brush)win.FindResource("Muted"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
        for (int i = 0; i < page.Sorts.Length; i++)
        {
            int n = i;
            bool on = i == page.SortBy;
            var b = new Button { Style = (Style)win.FindResource("Flat"), Content = page.Sorts[i].Label + (on ? by.Down ? " ↓" : " ↑" : ""), FontSize = 13, Padding = new Thickness(10, 5, 10, 5), ToolTip = on ? "Reihenfolge umkehren" : null };
            if (on) { b.Foreground = (Brush)win.FindResource("Aqua"); b.FontWeight = FontWeights.SemiBold; }
            b.Click += (s, e) =>
            {
                if (busy != null) return;
                if (n == page.SortBy) page.Sorts[n].Down = !page.Sorts[n].Down;
                page.SortBy = n;
                Render();
                Get<ListBox>("Rows").ScrollIntoView(page.Rows[0]);
            };
            bar.Children.Add(b);
        }
    }

    void RenderFooter()
    {
        Btn("QuickBtn").IsEnabled = busy == null;
        Btn("AdminBtn").IsEnabled = busy == null;
        if (page == null) return;
        bool free = busy == null;
        Get<ListBox>("Rows").IsEnabled = free;
        Text("Status", busy ?? page.Status);
        Btn("ScanBtn").Content = page.ScanText;
        Btn("ActBtn").Content = page.ActText;
        Btn("ExtraBtn").Content = page.ExtraText;
        Show(Btn("CancelBtn"), cancel != null);
        Show(Btn("ExtraBtn"), page.Extra != null && (page == space ? tree != null : page.Rows.Count > 0 || page == ai || page == big && onlyOld));
        Show(Btn("ActBtn"), page.Act != null && !(page == space && (tree == null || showTypes)));
        long bytes = page.Rows.Where(r => r.Checked).Sum(r => r.Bytes);
        int picked = page.Rows.Count(r => r.Checked);
        Get<Border>("Crumbs").IsEnabled = Get<Canvas>("Map").IsEnabled = free;
        Btn("ScanBtn").IsEnabled = Btn("ExtraBtn").IsEnabled = free;
        Btn("DropBtn").Content = page.DropText;
        Show(Btn("DropBtn"), page.Drop != null);
        Btn("DropBtn").IsEnabled = free && page.Scanned && picked > 0;
        Btn("ActBtn").IsEnabled = free && page.Scanned && (page == junk ? bytes > 0 : picked > 0);
        Text("Selected", page.Act != null && page.Scanned && !(page == space && showTypes) ? (page == empty ? picked.ToString("N0") : Core.Size(bytes)) + " ausgewählt" : "");
    }

    void OnPick(Row r) { RenderFooter(); }

    void Busy(string text) { busy = text; RenderFooter(); }

    // Jede Seite sucht beim ersten Öffnen von selbst.
    void SearchOnOpen()
    {
        // Wer weiterklickt, soll nicht auf die Suche der vorigen Seite warten. Sie beginnt beim nächsten Öffnen neu.
        if (searching != null && searching != page && cancel != null)
        {
            searching.Tried = false;
            cancel.Cancel();
        }
        if (page == null || page.Scanned || page.Tried || busy != null) return;   // ist noch etwas aktiv, startet Run danach die Suche
        page.Tried = true;
        searching = page;
        Run(page.First ?? page.Scan);
    }

    async void Run(Func<Task> work)
    {
        if (busy != null) return;
        Page target = page;
        Busy("Einen Moment …");
        try { await work(); }
        catch (OperationCanceledException) { if (target != null) target.Status = "Abgebrochen."; }
        catch (Exception ex) { if (target != null) target.Status = "Das hat nicht geklappt: " + ex.Message; }
        cancel = null;
        busy = null;
        searching = null;
        Render();
        SearchOnOpen();
    }

    async Task<T> Cancellable<T>(string text, Func<CancellationToken, T> work)
    {
        cancel = new CancellationTokenSource();
        CancellationToken token = cancel.Token;
        Busy(text);
        try { return await Task.Run(() => work(token)); }
        finally { cancel = null; }
    }

    // ---------- Datenmüll ----------

    async Task ScanJunk()
    {
        long total = 0;
        foreach (Row r in junk.Rows)
        {
            var c = (Category)r.Tag;
            r.Note = Hint(c);
            if (r.Enabled)
            {
                Busy("Prüfe: " + c.Name + " …");
                c.Scan = await Task.Run(() => c.Bin ? Shell.QueryBin() : Core.Scan(c.Roots, c.MinAgeDays));
                r.Bytes = c.Scan.Bytes;
                r.Right = Core.Size(r.Bytes);
                total += r.Bytes;
            }
            r.Refresh();
        }
        junk.Scanned = true;
        junk.Status = "Insgesamt " + Core.Size(total) + " gefunden.";
        Text("FoundText", Core.Size(total) + " Datenmüll gefunden.");
    }

    async Task CleanJunk()
    {
        var chosen = junk.Rows.Where(r => r.Checked && r.Bytes > 0).Select(r => (Category)r.Tag).ToList();
        int wanted = chosen.Count;
        chosen = await CloseForJunk(chosen);
        if (chosen == null) return;
        if (chosen.Count == 0) { junk.Status = "Nichts gelöscht, weil die Programme noch offen sind."; return; }
        string note = chosen.Count < wanted ? "\n\nÜbersprungen wird, was noch offen ist." : "";
        if (!await Ask("Endgültig löschen?", string.Join("\n\n", chosen.Select(c => c.Name + " (" + Core.Size(c.Scan.Bytes) + ")\n" + c.Deletes)) + note, "Löschen", "Abbrechen")) return;

        long freed = 0; int skipped = 0; bool binFailed = false;
        foreach (Category c in chosen)
        {
            Busy("Räume auf: " + c.Name + " …");
            if (c.Bin)
            {
                if (await Task.Run(() => Shell.EmptyBin())) { freed += c.Scan.Bytes; Journal.Add("gelöscht", c.Name, c.Scan.Bytes); } else binFailed = true;
                Stale(bin);
                continue;
            }
            CleanResult r = await Task.Run(() => Core.Clean(c.Scan, c.MinAgeDays));
            freed += r.Bytes; skipped += r.Skipped;
            if (r.Deleted > 0) Journal.Add("gelöscht", c.Name, r.Bytes);
        }
        Stale(history);
        await ScanJunk();
        junk.Status = Core.Size(freed) + " gelöscht." +
            (skipped > 0 ? " " + skipped.ToString("N0") + " Dateien übersprungen, weil sie benutzt werden oder geschützt sind." : "") +
            (binFailed ? " Der Papierkorb konnte nicht geleert werden." : "");
    }

    // ---------- Große Dateien und Duplikate ----------

    // Auf C: nur die persönlichen Ordner, alle weiteren eingebauten Laufwerke komplett.
    static string[] SearchRoots()
    {
        string system = Path.GetPathRoot(Environment.SystemDirectory);
        return Shell.PersonalFolders().Concat(DriveInfo.GetDrives()
            .Where(d => d.DriveType == DriveType.Fixed && d.IsReady && !d.Name.Equals(system, StringComparison.OrdinalIgnoreCase)).Select(d => d.Name)).ToArray();
    }

    Row FileRow(FileInfo f, object tag, string note)
    {
        return new Row { Title = f.Name, Sub = note + f.LastWriteTime.ToString("dd.MM.yyyy") + "  ·  " + f.DirectoryName, Right = Core.Size(Core.SizeOnDisk(f)), Bytes = Core.SizeOnDisk(f), Date = f.LastWriteTime, Path = f.FullName, Button = "Zeigen", Tag = tag, Changed = OnPick };
    }

    async Task ScanBig()
    {
        string[] roots = SearchRoots();
        var known = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        allBig = await Cancellable("Suche große Dateien …", t => Core.FindBig(roots, 100L << 20, t).Select(f =>
        {
            bool program = Core.BelongsToProgram(f.Directory, roots, known);
            Row r = FileRow(f, f, program ? "Gehört zu Programm oder Spiel  ·  " : "");
            r.OfProgram = program;
            return r;
        }).ToList());
        big.Scanned = true;
        ShowBig();
    }

    async Task DeleteBig() { await Recycle(big, big.Rows.Where(r => r.Checked).ToList(), ScanBig); }

    async Task ScanDup()
    {
        string[] roots = SearchRoots();
        var progress = new Progress<string>(s => { if (cancel != null) Busy(s); });
        List<List<FileInfo>> groups = await Cancellable("Suche doppelte Dateien …", t => Core.FindDuplicates(roots, 1L << 20, t, progress));
        dup.Rows = new List<Row>();
        foreach (List<FileInfo> g in groups)
        {
            int first = dup.Rows.Count;
            dup.Rows.AddRange(g.Select(f => FileRow(f, g, "")));
            dup.Rows[first].Head = g.Count + " gleiche Dateien";
        }
        dup.Scanned = true;
        dup.Empty = "Keine Duplikate gefunden.";
        dup.Status = groups.Count + " Gruppen. Die Kopien belegen zusammen " + Core.Size(groups.Sum(g => g[0].Length * (g.Count - 1))) + ".";
    }

    // Behält je Gruppe die älteste Datei.
    void SelectCopies()
    {
        foreach (Row r in dup.Rows) r.SetQuiet(r.Head == null);
        dup.Status = "Je Gruppe bleibt die älteste Datei erhalten. Prüfe die Auswahl, bevor du löschst.";
        RenderFooter();
    }

    async Task DeleteDup()
    {
        var chosen = dup.Rows.Where(r => r.Checked).ToList();
        // Gruppen, von denen danach keine unveränderte Datei mehr da wäre: warnen, aber die Entscheidung überlassen.
        List<string> lost = await Task.Run(() => dup.Rows.GroupBy(r => r.Tag).Where(g => g.Any(r => r.Checked) && !g.Any(r => !r.Checked && Unchanged(r, (List<FileInfo>)g.Key)))
            .Select(g => g.First().Title).ToList());
        if (lost.Count == 0) { await Recycle(dup, chosen, ScanDup); return; }
        string text = "Von diesen Dateien bleibt danach kein Exemplar übrig:\n\n" + string.Join("\n", lost.Take(10)) + (lost.Count > 10 ? "\n… und " + (lost.Count - 10) + " weitere" : "") +
            "\n\nInsgesamt " + (chosen.Count == 1 ? "kommt 1 Datei" : "kommen " + chosen.Count + " Dateien") + " in den Papierkorb. Auf der Seite „Papierkorb“ kannst du sie zurückholen, bis er geleert wird.";
        if (await Ask("Wirklich alle Exemplare löschen?", text, "Trotzdem löschen", "Abbrechen")) await Recycle(dup, chosen, ScanDup, true);
    }

    static bool Unchanged(Row r, List<FileInfo> group)
    {
        FileInfo old = group.First(f => f.FullName == r.Path);
        var now = new FileInfo(r.Path);
        return now.Exists && now.Length == old.Length && now.LastWriteTimeUtc == old.LastWriteTimeUtc;
    }

    async Task Recycle(Page p, List<Row> chosen, Func<Task> rescan, bool confirmed = false)
    {
        string names = string.Join("\n", chosen.Take(10).Select(r => (r.IsFolder ? "Ordner " : "") + r.Title + " (" + r.Right + ")")) + (chosen.Count > 10 ? "\n… und " + (chosen.Count - 10) + " weitere" : "");
        if (!confirmed && !await Ask((chosen.Count == 1 ? "1 Eintrag" : chosen.Count + " Einträge") + " in den Papierkorb?", names, "Verschieben", "Abbrechen")) return;
        await MoveToBin(chosen);
        var gone = chosen.Where(r => !Exists(r.Path)).ToList();
        int moved = gone.Count;
        if (moved == 0) { p.Status = "Nichts gelöscht."; return; }
        Journal.Add("papierkorb", gone[0].Title + (moved > 1 ? " und " + (moved - 1) + " weitere" : ""), gone.Sum(r => r.Bytes));
        Stale(bin); Stale(history);
        await rescan();
        p.Status = moved + " von " + chosen.Count + " entfernt. Zurückholen kannst du sie auf der Seite „Papierkorb“. Platz wird erst frei, wenn du ihn leerst.";
    }

    // ---------- Autostart ----------

    async Task ScanAuto()
    {
        List<StartupEntry> entries = await Task.Run(() => StartupEntry.All());
        auto.Rows = entries.Select(e =>
        {
            var r = new Row { Title = e.Name, Sub = (e.Machine && !admin ? "Nur als Administrator änderbar  ·  " : "") + e.Command, Tag = e, Enabled = !e.Machine || admin, Changed = ToggleStartup };
            r.SetQuiet(e.Enabled);
            return r;
        }).ToList();
        auto.Scanned = true;
        CountStartup();
    }

    void CountStartup() { auto.Status = auto.Rows.Count(r => r.Checked) + " von " + auto.Rows.Count + " Programmen starten mit Windows."; }

    void ToggleStartup(Row r)
    {
        try { ((StartupEntry)r.Tag).Set(r.Checked); CountStartup(); }
        catch (Exception ex) { r.SetQuiet(!r.Checked); auto.Status = "Konnte nicht geändert werden: " + ex.Message; }
        RenderFooter();
    }

    // ---------- Hilfen ----------

    async Task<bool> Ask(string title, string text, string yes, string no) { return await Choose(title, text, yes, null, no) == 1; }

    Task<int> Choose(string title, string text, string yes, string alt, string no)
    {
        answer = new TaskCompletionSource<int>();
        Text("DialogTitle", title);
        Text("DialogText", text);
        Show(Get<Image>("DialogImage"), false);
        Show(Get<PasswordBox>("DialogKey"), false);
        Show(Btn("DialogYes"), yes != null);
        Btn("DialogYes").Content = yes;
        Show(Btn("DialogAlt"), alt != null);
        Btn("DialogAlt").Content = alt;
        Btn("DialogNo").Content = no;
        Show(Get<Grid>("Dialog"), true);
        Btn("DialogNo").Focus();
        return answer.Task;
    }

    void Answer(int choice)
    {
        if (answer == null) return;
        Show(Get<Grid>("Dialog"), false);
        var a = answer;
        answer = null;
        a.SetResult(choice);
    }

    static bool Start(string file, string args)
    {
        try { Process.Start(new ProcessStartInfo(file, args) { UseShellExecute = true }); return true; }
        catch (Win32Exception) { return false; }
    }

    void RestartAsAdmin()
    {
        try { Process.Start(new ProcessStartInfo(Assembly.GetExecutingAssembly().Location) { UseShellExecute = true, Verb = "runas" }); }
        catch (Win32Exception) { return; }   // Abfrage abgelehnt
        win.Close();
    }

    // Nur zum Prüfen: öffnet alle Seiten, speichert Bilder und beendet sich. Löscht nichts.
    async Task Preview(string folder)
    {
        await Task.Delay(2500); Snap(folder, "0");
        for (int i = 1; i < pages.Length; i++)
        {
            Get<RadioButton>("Nav" + i).IsChecked = true;
            if (pages[i] == space)
            {
                await Task.Delay(300); Snap(folder, "1-leer");
                ViewFolders("C:", new[] { "C:\\" });
                while (busy != null) await Task.Delay(100);
                await Task.Delay(500); Snap(folder, "1-laufwerk");
                ToggleTypes(); await Task.Delay(300); Snap(folder, "1-typen");
                OpenFolder(tree.Root.Children.First(c => c.Name == "Users"));
                for (int k = 0; k < 4 && this.folder.Children.Count > 0; k++) { OpenFolder(this.folder.Children.OrderByDescending(c => c.Bytes).First()); await Task.Delay(300); Snap(folder, "1-tief" + k); }
            }
            else if (!pages[i].Tried) Run(pages[i].Scan);
            while (busy != null) await Task.Delay(100);
            if (pages[i] == dup) SelectCopies();
            await Task.Delay(500); Snap(folder, i.ToString());
        }
        Task<bool> ask = Ask("Endgültig löschen?", "Beispiel (1 GB)\nNoch ein Beispiel (200 MB)", "Löschen", "Abbrechen");
        await Task.Delay(300); Snap(folder, "dialog");
        Answer(0);
        await ask;
        win.Close();
    }

    void Snap(string folder, string name)
    {
        var root = Get<Grid>("Root");
        var b = new RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        b.Render(root);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(b));
        using (var f = File.Create(Path.Combine(folder, name + ".png"))) png.Save(f);
    }

    [STAThread]
    public static void Main(string[] args)
    {
        if (args.Length == 1 && args[0] == "--erinnern") { Reminder.Run(Exe); return; }
        var application = new Application();
        var app = new App();
        if (args.Length == 2 && args[0] == "--vorschau") app.win.Loaded += async (s, e) => await app.Preview(args[1]);
        application.Run(app.win);
    }
}
