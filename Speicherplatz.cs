// Die Seite „Speicherplatz“: Ordnergrößen scannen, durchklicken, Kacheln, Dateitypen, CSV.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Path = System.IO.Path;

// Ein Ordner mit der Summe seines gesamten Inhalts. Dateien werden erst beim Öffnen gelesen.
public class FolderNode
{
    public string Name, Path;          // Path = null: künstliche Sammelebene über mehreren Ordnern
    public FolderNode Parent;
    public long Bytes, Files;
    public DateTime Modified;
    public List<FolderNode> Children = new List<FolderNode>();
    public List<Row> Items;            // gesetzt: diese Dateien zeigen, statt den Ordner zu lesen (Papierkorb)
    public string Origin;              // Papierkorb: Ordner, aus dem gelöscht wurde

    // Nach dem Löschen: zieht die Größe hier und in allen Ordnern darüber ab.
    public void Subtract(long bytes, long files)
    {
        for (FolderNode n = this; n != null; n = n.Parent) { n.Bytes -= bytes; n.Files -= files; }
    }
}

public class TypeSum { public long Bytes, Files; }

public class TreeScan
{
    public FolderNode Root;
    public long FilesSeen;
    public int Unreadable;
    public bool IsBin;
    public List<FileInfo> Big;         // gesetzt: sammelt nebenbei alle Dateien ab 100 MB
    public Dictionary<string, TypeSum> Types = new Dictionary<string, TypeSum>(StringComparer.OrdinalIgnoreCase);
}

public static partial class Core
{
    public static void ScanTree(TreeScan scan, string name, string[] paths, CancellationToken token)
    {
        if (paths.Length == 1) scan.Root = ScanFolder(new DirectoryInfo(paths[0]), null, scan, token, 0);
        else
        {
            scan.Root = new FolderNode { Name = name };
            foreach (string p in paths)
            {
                FolderNode n = ScanFolder(new DirectoryInfo(p), scan.Root, scan, token, 0);
                n.Name = p;
                AddChild(scan.Root, n);
            }
        }
        token.ThrowIfCancellationRequested();
    }

    // Liest den Papierkorb über die Windows-Shell, denn auf der Platte heißen die Dateien dort nur „$R…“.
    public static void ScanBin(TreeScan scan, CancellationToken token)
    {
        scan.IsBin = true;
        scan.Root = new FolderNode { Name = "Papierkorb", Items = new List<Row>() };
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application"));
        dynamic bin = shell.NameSpace(10);
        foreach (dynamic item in bin.Items())
        {
            token.ThrowIfCancellationRequested();
            string path = item.Path, name = item.Name, origin = bin.GetDetailsOf(item, 1);
            if (Directory.Exists(path))
            {
                FolderNode n = ScanFolder(new DirectoryInfo(path), scan.Root, scan, token, 0);
                n.Name = name;
                n.Origin = origin;
                AddChild(scan.Root, n);
                continue;
            }
            var f = new FileInfo(path);
            if (!f.Exists) continue;
            if (!name.EndsWith(f.Extension, StringComparison.OrdinalIgnoreCase)) name += f.Extension;   // Windows blendet Endungen aus
            long size = SizeOnDisk(f);
            scan.Root.Items.Add(new Row { Title = name, Path = path, Bytes = size, Date = f.LastWriteTime, Sub = "war in " + origin });
            scan.Root.Bytes += size;
            scan.Root.Files++;
            scan.FilesSeen++;
            AddType(scan.Types, f.Extension, size, 1);
        }
        token.ThrowIfCancellationRequested();
    }

    static void AddChild(FolderNode parent, FolderNode child)
    {
        parent.Children.Add(child);
        parent.Bytes += child.Bytes;
        parent.Files += child.Files;
        if (child.Modified > parent.Modified) parent.Modified = child.Modified;
    }

    static FolderNode ScanFolder(DirectoryInfo dir, FolderNode parent, TreeScan scan, CancellationToken token, int depth)
    {
        var node = new FolderNode { Name = dir.Name, Path = dir.FullName, Parent = parent };
        if (token.IsCancellationRequested) return node;
        FileSystemInfo[] entries;
        try { entries = dir.GetFileSystemInfos(); }
        catch (Exception) { Interlocked.Increment(ref scan.Unreadable); return node; }

        var dirs = new List<DirectoryInfo>();
        var types = new Dictionary<string, TypeSum>(StringComparer.OrdinalIgnoreCase);
        foreach (FileSystemInfo e in entries)
        {
            var sub = e as DirectoryInfo;
            if (sub != null) { if (!IsLink(sub)) dirs.Add(sub); continue; }
            long size = SizeOnDisk((FileInfo)e);
            node.Bytes += size;
            node.Files++;
            if (e.LastWriteTime > node.Modified) node.Modified = e.LastWriteTime;
            AddType(types, e.Extension, size, 1);
            if (scan.Big != null && size >= 100L << 20) lock (scan.Big) scan.Big.Add((FileInfo)e);
        }
        Interlocked.Add(ref scan.FilesSeen, node.Files);
        lock (scan.Types)
            foreach (var t in types) AddType(scan.Types, t.Key, t.Value.Bytes, t.Value.Files);

        if (depth < 4)
            Parallel.ForEach(dirs, new ParallelOptions { MaxDegreeOfParallelism = 8 }, d =>
            {
                FolderNode child = ScanFolder(d, node, scan, token, depth + 1);
                lock (node) AddChild(node, child);
            });
        else
            foreach (DirectoryInfo d in dirs) AddChild(node, ScanFolder(d, node, scan, token, depth + 1));
        return node;
    }

    static void AddType(Dictionary<string, TypeSum> types, string extension, long bytes, long files)
    {
        TypeSum t;
        if (!types.TryGetValue(extension, out t)) types[extension] = t = new TypeSum();
        t.Bytes += bytes;
        t.Files += files;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern uint GetCompressedFileSizeW(string path, out uint high);

    // Wirklich belegter Platz: Cloud-Dateien zählen 0. Sparse-Dateien (z. B. virtuelle Festplatten) und
    // komprimierte Dateien belegen oft viel weniger, als ihre Länge angibt.
    public static long SizeOnDisk(FileInfo f)
    {
        if (IsCloudOnly(f)) return 0;
        if ((f.Attributes & (FileAttributes.SparseFile | FileAttributes.Compressed)) == 0) return f.Length;
        uint high, low = GetCompressedFileSizeW(f.FullName, out high);
        if (low == uint.MaxValue && Marshal.GetLastWin32Error() != 0) return f.Length;
        return ((long)high << 32) | low;
    }

    public static bool IsSameOrUnder(string path, string folder)
    {
        return (path.TrimEnd('\\') + "\\").StartsWith(folder.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
    }

    // Was Windows oder Programme brauchen, lässt sich ansehen, aber nicht löschen.
    public static bool IsProtected(string path)
    {
        string first = path.Substring(Path.GetPathRoot(path).Length).Split('\\')[0];
        if (first == "" || first.StartsWith("$") || SystemDirs.Contains(first)) return true;
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (IsSameOrUnder(profile, path) || IsSameOrUnder(path, Path.Combine(profile, "AppData"))) return true;
        if (Shell.PersonalFolders().Any(p => !string.IsNullOrEmpty(p) && IsSameOrUnder(p, path))) return true;
        try { return (File.GetAttributes(path) & FileAttributes.System) != 0; }
        catch (Exception) { return true; }
    }
}

public partial class App
{
    TreeScan tree;
    FolderNode folder;      // gerade geöffneter Ordner
    bool showTypes;

    void ViewFolders(string name, string[] paths, string mark = null)
    {
        if (busy != null) return;
        space.Tried = true;   // hier wird gezielt gesucht, nicht automatisch
        Get<RadioButton>("Nav1").IsChecked = true;
        Run(() => ScanFolders(name, paths, mark));
    }

    void ViewCategory(Category c)
    {
        if (c.Bin)
        {
            if (busy != null) return;
            space.Tried = true;
            Get<RadioButton>("Nav1").IsChecked = true;
            Run(() => ScanInto("Papierkorb", (scan, t) => OnShellThread(() => Core.ScanBin(scan, t)), null));
            return;
        }
        ViewFolders(c.Name, c.Roots.Where(Directory.Exists).ToArray());
    }

    async Task PickFolder()
    {
        using (var d = new System.Windows.Forms.FolderBrowserDialog { Description = "Welchen Ordner möchtest du untersuchen?", ShowNewFolderButton = false })
            if (d.ShowDialog() == System.Windows.Forms.DialogResult.OK) await ScanFolders(d.SelectedPath, new[] { d.SelectedPath });
    }

    // Die Windows-Shell verlangt einen eigenen STA-Thread.
    static void OnShellThread(Action work)
    {
        Exception error = null;
        var thread = new Thread(() => { try { work(); } catch (Exception ex) { error = ex; } });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        thread.Join();
        if (error is OperationCanceledException) throw new OperationCanceledException();
        if (error != null) throw new InvalidOperationException(error.Message, error);
    }

    Task ScanSystemDrive()
    {
        string drive = Path.GetPathRoot(Environment.SystemDirectory);
        return ScanFolders(drive.TrimEnd('\\'), new[] { drive });
    }

    Task ScanFolders(string name, string[] paths, string mark = null)
    {
        return ScanInto(name, (scan, t) => Core.ScanTree(scan, name, paths, t), mark);
    }

    async Task ScanInto(string name, Action<TreeScan, CancellationToken> work, string mark)
    {
        var scan = new TreeScan();
        var ticker = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        ticker.Tick += (s, e) => { if (cancel != null) Busy("Scanne " + name + " … " + Interlocked.Read(ref scan.FilesSeen).ToString("N0") + " Dateien"); };
        ticker.Start();
        try { await Cancellable("Scanne " + name + " …", t => { work(scan, t); return true; }); }
        finally { ticker.Stop(); }
        tree = scan;
        space.Scanned = true;
        if (scan.Root.Path != null && Path.GetDirectoryName(scan.Root.Path) == null)
        {
            await Task.Run(() => Journal.SaveScan(scan.Root, admin, DateTime.Today));
            Stale(history);
        }
        space.Empty = scan.IsBin ? "Der Papierkorb ist leer." : "Dieser Ordner ist leer.";
        OpenFolder(tree.Root);
        Row found = mark == null ? null : space.Rows.FirstOrDefault(r => mark.Equals(r.Path, StringComparison.OrdinalIgnoreCase));
        if (found == null) return;
        found.Marked = true;
        found.Refresh();
        if (page == space) Get<ListBox>("Rows").ScrollIntoView(found);
    }

    void OpenFolder(FolderNode n)
    {
        folder = n;
        showTypes = false;
        space.ExtraText = "Dateitypen";
        var rows = n.Children.Select(c => new Row { Title = c.Name, Path = c.Path, Bytes = c.Bytes, Date = c.Modified, Tag = c, IsFolder = true, Icon = "\uE8B7",
            Sub = (c.Origin != null ? "war in " + c.Origin + "  ·  " : "") + c.Files.ToString("N0") + " Dateien" + (c.Files > 0 ? "  ·  geändert " + c.Modified.ToString("dd.MM.yyyy") : "") }).ToList();
        if (n.Items != null) rows.AddRange(n.Items.Select(i => new Row { Title = i.Title, Path = i.Path, Bytes = i.Bytes, Date = i.Date, Sub = i.Sub, Icon = "\uE8A5" }));
        else if (n.Path != null)
        {
            try
            {
                rows.AddRange(new DirectoryInfo(n.Path).GetFiles().Select(f => new Row { Title = f.Name, Path = f.FullName, Bytes = Core.SizeOnDisk(f), Date = f.LastWriteTime, Icon = "\uE8A5",
                    Sub = "geändert " + f.LastWriteTime.ToString("dd.MM.yyyy") }));
            }
            catch (Exception) { }   // kein Zugriff: die Statuszeile nennt die Zahl gesperrter Ordner
        }
        foreach (Row r in rows)
        {
            r.Right = Core.Size(r.Bytes);
            r.Percent = n.Bytes > 0 ? Math.Min(100, 100.0 * r.Bytes / n.Bytes) : 0;
            r.Enabled = !Core.IsProtected(r.Path);
            if (!r.Enabled && !tree.IsBin) r.Sub = "Geschützt  ·  " + r.Sub;
            r.Changed = OnPick;
        }
        space.Status = Core.Size(n.Bytes) + " in " + n.Files.ToString("N0") + " Dateien." +
            (tree.Unreadable > 0 ? " " + tree.Unreadable.ToString("N0") + " Ordner waren nicht lesbar" + (admin ? "." : ", als Administrator siehst du mehr.") : "") +
            (tree.IsBin ? " Zurückholen und löschen geht auf der Seite „Papierkorb“." : "");
        ShowRows(rows);
    }

    void ShowRows(IEnumerable<Row> rows)
    {
        space.Rows = rows.ToList();
        Render();
        if (page == space && space.Rows.Count > 0) Get<ListBox>("Rows").ScrollIntoView(space.Rows[0]);
    }

    void OpenRow(Row r)
    {
        if (r.IsFolder) OpenFolder((FolderNode)r.Tag);
        else ShowFile(r);
    }

    // Angaben zu einer Datei, bei Bildern mit Vorschau. Die Datei selbst wird nicht ausgeführt.
    void ShowFile(Row r)
    {
        if (answer != null || busy != null) return;
        bool bin = tree != null && tree.IsBin && folder.Parent == null;
        Choose(r.Title, "Größe: " + r.Right + "\nGeändert: " + r.Date.ToString("dd.MM.yyyy HH:mm") + "\n" + (bin ? "Papierkorb, " + r.Sub : "Ordner: " + Path.GetDirectoryName(r.Path)), null, null, "Schließen");
        if (r.Bytes == 0 || r.Bytes > 60 << 20 || !new[] { ".jpg", ".jpeg", ".png", ".bmp", ".gif", ".tif", ".tiff", ".ico" }.Contains(Path.GetExtension(r.Path).ToLowerInvariant())) return;
        try
        {
            var picture = new BitmapImage();
            picture.BeginInit();
            picture.CacheOption = BitmapCacheOption.OnLoad;   // Datei danach nicht gesperrt halten
            picture.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            picture.DecodePixelWidth = 440;
            picture.UriSource = new Uri(r.Path);
            picture.EndInit();
            Get<Image>("DialogImage").Source = picture;
            Show(Get<Image>("DialogImage"), true);
        }
        catch (Exception) { }   // kaputtes oder unbekanntes Bild: nur die Angaben zeigen
    }

    // Ordner über dem gescannten Bereich, null bei Laufwerken, Papierkorb und Sammelansichten.
    string Above(FolderNode n)
    {
        return n.Parent != null || n.Path == null ? null : Path.GetDirectoryName(n.Path.TrimEnd('\\'));
    }

    bool GoUp()
    {
        if (page != space || busy != null || tree == null) return false;
        if (showTypes) OpenFolder(folder);
        else if (folder.Parent != null) OpenFolder(folder.Parent);
        else if (Above(folder) != null) ViewFolders(Above(folder), new[] { Above(folder) }, folder.Path);
        return true;
    }

    void ToggleTypes()
    {
        if (showTypes) { OpenFolder(folder); return; }
        showTypes = true;
        space.ExtraText = "Ordner";
        long total = Math.Max(1, tree.Types.Values.Sum(t => t.Bytes));
        space.Status = tree.Types.Count.ToString("N0") + " Dateitypen im gesamten gescannten Bereich.";
        ShowRows(tree.Types.Select(t => new Row { Title = t.Key == "" ? "Ohne Endung" : t.Key.ToLowerInvariant(), Icon = "\uE8A5", Pickable = false,
            Sub = t.Value.Files.ToString("N0") + " Dateien", Right = Core.Size(t.Value.Bytes), Bytes = t.Value.Bytes, Percent = 100.0 * t.Value.Bytes / total }));
    }

    async Task DeleteFromFolder()
    {
        FolderNode here = folder;
        var chosen = space.Rows.Where(r => r.Checked).ToList();
        await Recycle(space, chosen, () =>
        {
            foreach (Row r in chosen.Where(r => !Exists(r.Path)))
            {
                var n = r.Tag as FolderNode;
                here.Subtract(r.Bytes, n == null ? 1 : n.Files);
                if (n != null) here.Children.Remove(n);
            }
            OpenFolder(here);
            return Task.FromResult(true);
        });
    }

    static bool Exists(string path) { return File.Exists(path) || Directory.Exists(path); }

    void RenderSpace()
    {
        bool on = page == space, map = on && tree != null && !showTypes;
        Show(Get<Border>("Crumbs"), on);
        Show(Get<Border>("MapFrame"), map);
        Show(Btn("CsvBtn"), tree != null);
        Get<ColumnDefinition>("MapColumn").Width = map ? new GridLength(2, GridUnitType.Star) : new GridLength(0);
        if (!on) return;
        var drives = Get<StackPanel>("DriveList");
        if (drives.Children.Count == 0)
            foreach (DriveInfo d in DriveInfo.GetDrives().Where(d => d.IsReady && (d.DriveType == DriveType.Fixed || d.DriveType == DriveType.Removable)))
            {
                string root = d.Name, name = root.TrimEnd('\\');
                var b = new Button { Content = name + " scannen", Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(0, 0, 8, 0), FontSize = 13 };
                b.Click += (s, e) => ViewFolders(name, new[] { root });
                drives.Children.Add(b);
            }
        var crumbs = Get<StackPanel>("CrumbList");
        crumbs.Children.Clear();
        for (FolderNode n = tree == null ? null : folder; n != null; n = n.Parent)
        {
            FolderNode target = n;
            var b = new Button { Content = n.Name.TrimEnd('\\'), Style = (Style)win.FindResource("Flat"), Padding = new Thickness(8, 6, 8, 6), FontSize = 13 };
            b.Click += (s, e) => OpenFolder(target);
            crumbs.Children.Insert(0, b);
            if (n.Parent != null) crumbs.Children.Insert(0, new TextBlock { Text = "›", Foreground = (Brush)win.FindResource("Muted"), VerticalAlignment = VerticalAlignment.Center });
        }
        // Auch die Ordner über dem gescannten Bereich sind erreichbar, sie werden dann neu gescannt.
        for (string up = tree == null ? null : Above(tree.Root); up != null; up = Path.GetDirectoryName(up))
        {
            string target = up, label = Path.GetFileName(up);
            var b = new Button { Content = label == "" ? up.TrimEnd('\\') : label, Style = (Style)win.FindResource("Flat"), Padding = new Thickness(8, 6, 8, 6), FontSize = 13, Foreground = (Brush)win.FindResource("Muted"), ToolTip = "Diesen Ordner scannen" };
            b.Click += (s, e) => ViewFolders(target, new[] { target });
            crumbs.Children.Insert(0, new TextBlock { Text = "›", Foreground = (Brush)win.FindResource("Muted"), VerticalAlignment = VerticalAlignment.Center });
            crumbs.Children.Insert(0, b);
        }
        Get<ScrollViewer>("CrumbScroll").ScrollToRightEnd();
        DrawMap();
    }

    // Kachelansicht: Je größer die Fläche, desto mehr Platz belegt der Eintrag.
    void DrawMap()
    {
        var map = Get<Canvas>("Map");
        map.Children.Clear();
        if (tree != null)
        {
            Text("MapTitle", folder.Name.TrimEnd('\\') + "  ·  " + Core.Size(folder.Bytes));
            Btn("MapUp").IsEnabled = folder.Parent != null || Above(folder) != null;
        }
        if (page != space || tree == null || showTypes || map.ActualWidth < 20 || map.ActualHeight < 20) return;
        var rows = space.Rows.Where(r => r.Bytes > 0).OrderByDescending(r => r.Bytes).Take(40).ToList();
        List<Rect> tiles = Squarify(rows.Select(r => (double)r.Bytes).ToList(), new Rect(0, 0, map.ActualWidth, map.ActualHeight));
        for (int i = 0; i < rows.Count; i++)
        {
            Row r = rows[i];
            Rect t = tiles[i];
            if (t.Width < 5 || t.Height < 5) continue;
            byte alpha = (byte)Math.Max(60, 190 - i * 9);
            var tile = new Button { Style = (Style)win.FindResource("Tile"), Width = t.Width - 3, Height = t.Height - 3, Focusable = false, ToolTip = r.Title + "\n" + r.Right,
                Background = new SolidColorBrush(r.IsFolder ? Color.FromArgb(alpha, 30, 140, 130) : Color.FromArgb(alpha, 36, 98, 168)) };
            if (t.Width > 64 && t.Height > 44)
                tile.Content = new TextBlock { Text = r.Title + "\n" + r.Right, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis };
            tile.Click += (s, e) => { OpenRow(r); if (r.IsFolder) ZoomFrom(t); };
            Canvas.SetLeft(tile, t.X);
            Canvas.SetTop(tile, t.Y);
            map.Children.Add(tile);
        }
    }

    // Der geöffnete Ordner wächst aus der angeklickten Kachel heraus.
    void ZoomFrom(Rect tile)
    {
        var map = Get<Canvas>("Map");
        if (!SystemParameters.ClientAreaAnimation || map.ActualWidth < 1 || map.ActualHeight < 1) return;
        var scale = new ScaleTransform();
        var move = new TranslateTransform();
        map.RenderTransform = new TransformGroup { Children = { scale, move } };
        var time = TimeSpan.FromMilliseconds(320);
        Func<double, double, DoubleAnimation> to = (from, end) => new DoubleAnimation(from, end, time) { EasingFunction = new CubicEase() };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, to(tile.Width / map.ActualWidth, 1));
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, to(tile.Height / map.ActualHeight, 1));
        move.BeginAnimation(TranslateTransform.XProperty, to(tile.X, 0));
        move.BeginAnimation(TranslateTransform.YProperty, to(tile.Y, 0));
        map.BeginAnimation(UIElement.OpacityProperty, to(0.3, 1));
    }

    // „Squarified Treemap“: füllt die Fläche streifenweise mit möglichst quadratischen Kacheln. Werte absteigend sortiert.
    public static List<Rect> Squarify(List<double> values, Rect area)
    {
        var result = new List<Rect>();
        double scale = area.Width * area.Height / Math.Max(1, values.Sum());
        int i = 0;
        while (i < values.Count)
        {
            double side = Math.Min(area.Width, area.Height), sum = 0, worst = double.MaxValue;
            if (side < 1) { result.Add(new Rect(0, 0, 0, 0)); i++; continue; }   // Fläche aufgebraucht
            int end = i;
            while (end < values.Count)
            {
                double next = sum + values[end] * scale;
                double ratio = Math.Max(side * side * values[i] * scale / (next * next), next * next / (side * side * values[end] * scale));
                if (end > i && ratio > worst) break;
                worst = ratio; sum = next; end++;
            }
            double thick = sum / side, pos = 0;
            bool column = area.Width >= area.Height;
            for (; i < end; i++)
            {
                double length = values[i] * scale / thick;
                result.Add(column ? new Rect(area.X, area.Y + pos, thick, length) : new Rect(area.X + pos, area.Y, length, thick));
                pos += length;
            }
            area = column ? new Rect(area.X + thick, area.Y, Math.Max(0, area.Width - thick), area.Height)
                          : new Rect(area.X, area.Y + thick, area.Width, Math.Max(0, area.Height - thick));
        }
        return result;
    }

    void ExportCsv()
    {
        if (tree == null || busy != null) return;
        var d = new Microsoft.Win32.SaveFileDialog { FileName = "Speicherplatz.csv", Filter = "CSV-Datei für Excel|*.csv" };
        if (d.ShowDialog(win) != true) return;
        Func<string, string> quote = t => "\"" + (t ?? "").Replace("\"", "\"\"") + "\"";
        var lines = new[] { "Name;Bytes;Größe;Anteil in Prozent;Pfad" }.Concat(space.Rows.Select(r =>
            string.Join(";", quote(r.Title), r.Bytes.ToString(), quote(r.Right), r.Percent.ToString("0.0"), quote(r.Path))));
        try { File.WriteAllLines(d.FileName, lines, new UTF8Encoding(true)); space.Status = "Gespeichert: " + d.FileName; }
        catch (Exception ex) { space.Status = "Speichern hat nicht geklappt: " + ex.Message; }
        RenderFooter();
    }
}
