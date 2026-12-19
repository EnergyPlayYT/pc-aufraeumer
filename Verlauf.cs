// Verlauf (was wurde frei, was wächst) und die Erinnerung, wenn ein Laufwerk fast voll ist.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;

public class JournalEntry { public DateTime Time; public string Kind, Name; public long Bytes; }

// Kleine Textdateien nur auf diesem PC. Geht das Schreiben schief, läuft die App einfach ohne Verlauf weiter.
public static class Journal
{
    public static string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PC-Aufraeumer");
    const string TimeFormat = "yyyy-MM-dd HH:mm:ss";
    static string LogFile { get { return Path.Combine(Folder, "verlauf.txt"); } }

    public static void Add(string kind, string name, long bytes)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            File.AppendAllText(LogFile, string.Join("\t", DateTime.Now.ToString(TimeFormat, CultureInfo.InvariantCulture), kind, bytes.ToString(CultureInfo.InvariantCulture), name.Replace('\t', ' ').Replace('\n', ' ').Replace('\r', ' ')) + "\r\n");
        }
        catch (Exception) { }
    }

    public static List<JournalEntry> All()
    {
        var list = new List<JournalEntry>();
        try
        {
            if (!File.Exists(LogFile)) return list;
            foreach (string line in File.ReadAllLines(LogFile))
            {
                string[] p = line.Split('\t');
                DateTime time; long bytes;
                if (p.Length == 4 && DateTime.TryParseExact(p[0], TimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out time) && long.TryParse(p[2], out bytes))
                    list.Add(new JournalEntry { Time = time, Kind = p[1], Bytes = bytes, Name = p[3] });
            }
        }
        catch (Exception) { }
        return list;
    }

    static IEnumerable<DriveInfo> Drives() { return DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady); }

    // Einmal am Tag den freien Platz merken.
    public static void NoteDrives()
    {
        try
        {
            var today = new HashSet<string>(All().Where(e => e.Kind == "platz" && e.Time.Date == DateTime.Today).Select(e => e.Name));
            foreach (DriveInfo d in Drives()) if (!today.Contains(d.Name)) Add("platz", d.Name, d.AvailableFreeSpace);
        }
        catch (Exception) { }
    }

    // Womit verglichen wird: möglichst mit einem Stand von vor mindestens einer Woche, sonst mit dem ältesten.
    static T Earlier<T>(List<T> items, Func<T, DateTime> time, DateTime now) where T : class
    {
        var before = items.Where(i => time(i).Date < now.Date).OrderBy(time).ToList();
        return before.LastOrDefault(i => time(i) <= now.AddDays(-7)) ?? before.FirstOrDefault();
    }

    // Ordnergrößen eines ganzen Laufwerks merken, um später zu zeigen, was gewachsen ist.
    public static void SaveScan(FolderNode root, bool admin, DateTime day)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            string start = "scan_" + root.Path[0] + (admin ? "_admin_" : "_");   // Als Administrator sieht man mehr, das lässt sich nicht vergleichen.
            var lines = new List<string>();
            Collect(root, 0, lines);
            File.WriteAllLines(Path.Combine(Folder, start + day.ToString("yyyy-MM-dd") + ".txt"), lines);
            foreach (string old in Directory.GetFiles(Folder, start + "????-??-??.txt").OrderByDescending(f => f).Skip(12)) File.Delete(old);
        }
        catch (Exception) { }
    }

    static void Collect(FolderNode n, int depth, List<string> lines)
    {
        if (n.Bytes < 50L << 20) return;
        lines.Add(n.Bytes + "\t" + n.Path);
        if (depth < 6) foreach (FolderNode c in n.Children) Collect(c, depth + 1, lines);
    }

    public class Growth { public string Path; public long Bytes; public DateTime Since; }

    // since = leer, wenn es noch keine zwei Stände gibt.
    public static List<Growth> Growing()
    {
        var result = new List<Growth>();
        try
        {
            if (!Directory.Exists(Folder)) return result;
            foreach (var series in Directory.GetFiles(Folder, "scan_*_????-??-??.txt").GroupBy(f => f.Substring(0, f.Length - 14)))
            {
                Func<string, DateTime> day = f => DateTime.ParseExact(f.Substring(f.Length - 14, 10), "yyyy-MM-dd", CultureInfo.InvariantCulture);
                List<string> files = series.OrderBy(f => f).ToList();
                string now = files.Last(), before = Earlier(files, day, day(now));
                if (before == null) continue;
                Dictionary<string, long> a = ReadScan(before), b = ReadScan(now);
                var grown = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
                foreach (var f in b)
                {
                    long old;
                    a.TryGetValue(f.Key, out old);
                    if (f.Value - old >= 500L << 20) grown[f.Key] = f.Value - old;
                }
                // Steckt der Zuwachs fast ganz in einem Unterordner, reicht es, den zu nennen.
                foreach (var g in grown.Where(g => Path.GetDirectoryName(g.Key) != null && !grown.Any(c => c.Key != g.Key && c.Value >= 0.8 * g.Value && Core.IsSameOrUnder(c.Key, g.Key))))
                    result.Add(new Growth { Path = g.Key, Bytes = g.Value, Since = day(before) });
            }
        }
        catch (Exception) { }
        return result.OrderByDescending(g => g.Bytes).Take(15).ToList();
    }

    static Dictionary<string, long> ReadScan(string file)
    {
        var d = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (string line in File.ReadAllLines(file)) { string[] p = line.Split('\t'); if (p.Length == 2) d[p[1]] = long.Parse(p[0]); }
        return d;
    }

    public static List<Row> Rows(out string summary)
    {
        List<JournalEntry> all = All();
        var rows = new List<Row>();
        foreach (DriveInfo d in Drives())
        {
            JournalEntry old = Earlier(all.Where(e => e.Kind == "platz" && e.Name == d.Name).ToList(), e => e.Time, DateTime.Now);
            long free = d.AvailableFreeSpace, less = old == null ? 0 : old.Bytes - free;
            rows.Add(new Row { Title = d.Name.TrimEnd('\\') + " " + d.VolumeLabel, Right = Core.Size(free) + " frei",
                Sub = old == null ? "Ab heute merkt sich die App den freien Platz. Ab morgen siehst du hier, wie er sich ändert."
                    : "Seit " + old.Time.ToString("dd.MM.yyyy") + (Math.Abs(less) < 100L << 20 ? " kaum verändert" : less > 0 ? " " + Core.Size(less) + " weniger frei" : " " + Core.Size(-less) + " mehr frei") });
        }
        if (rows.Count > 0) rows[0].Head = "Laufwerke";

        int first = rows.Count;
        rows.AddRange(Growing().Select(g => new Row { Title = Path.GetFileName(g.Path), Sub = Path.GetDirectoryName(g.Path) + "  ·  seit " + g.Since.ToString("dd.MM.yyyy"), Right = "+" + Core.Size(g.Bytes), Path = g.Path, Button = "Zeigen" }));
        if (rows.Count == first) rows.Add(new Row { Title = "Noch nichts", Sub = "Erscheint, wenn du ein Laufwerk unter „Speicherplatz“ an verschiedenen Tagen scannst und ein Ordner um mindestens 500 MB wächst." });
        rows[first].Head = "Diese Ordner wachsen";

        first = rows.Count;
        rows.AddRange(all.Where(e => Labels.ContainsKey(e.Kind)).Reverse().Take(300).Select(e => new Row { Title = Labels[e.Kind], Sub = e.Time.ToString("dd.MM.yyyy HH:mm") + "  ·  " + e.Name, Right = e.Bytes > 0 ? Core.Size(e.Bytes) : "–" }));
        if (rows.Count == first) rows.Add(new Row { Title = "Noch nichts", Sub = "Hier steht ab jetzt, was du aufräumst." });
        rows[first].Head = "Aufgeräumt";

        // Was nur im Papierkorb liegt, belegt noch Platz und zählt erst beim Leeren.
        var freed = all.Where(e => e.Kind == "gelöscht" || e.Kind == "deinstalliert").ToList();
        summary = Core.Size(freed.Sum(e => e.Bytes)) + " insgesamt frei geworden, davon " + Core.Size(freed.Where(e => e.Time > DateTime.Now.AddDays(-30)).Sum(e => e.Bytes)) + " in den letzten 30 Tagen.";
        return rows;
    }

    static readonly Dictionary<string, string> Labels = new Dictionary<string, string> { { "gelöscht", "Endgültig gelöscht" }, { "papierkorb", "In den Papierkorb verschoben" }, { "deinstalliert", "Deinstalliert" } };
}

// Eine Windows-Aufgabe startet die App alle paar Stunden kurz mit --erinnern. Ist genug Platz, beendet sie sich sofort.
public static class Reminder
{
    public static string TaskName = "PC-Aufraeumer Erinnerung";

    public static bool AlmostFull(long total, long free) { return free < total / 10 && free < 100L << 30; }

    static int Tasks(string args, out string output)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        using (Process p = Process.Start(start))
        {
            p.ErrorDataReceived += (s, e) => { };
            p.BeginErrorReadLine();
            output = p.StandardOutput.ReadToEnd();
            p.WaitForExit();
            return p.ExitCode;
        }
    }

    public static bool IsOn { get { string o; return Tasks("/Query /TN \"" + TaskName + "\"", out o) == 0; } }

    public static void Set(bool on, string exe)
    {
        string o;
        if (!on)
        {
            if (Tasks("/Delete /F /TN \"" + TaskName + "\"", out o) != 0 && IsOn) throw new InvalidOperationException("Windows hat die Aufgabe nicht entfernt.");
            return;
        }
        string user = SecurityElement.Escape(System.Security.Principal.WindowsIdentity.GetCurrent().User.Value);
        string xml = "<?xml version=\"1.0\" encoding=\"UTF-16\"?><Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">" +
            "<RegistrationInfo><Description>Meldet sich, wenn ein Laufwerk fast voll ist. Abschalten: in der App auf der Übersicht.</Description></RegistrationInfo>" +
            "<Triggers><TimeTrigger><Repetition><Interval>PT4H</Interval></Repetition><StartBoundary>" + DateTime.Now.AddHours(1).ToString("s") + "</StartBoundary></TimeTrigger></Triggers>" +
            "<Principals><Principal id=\"A\"><UserId>" + user + "</UserId><LogonType>InteractiveToken</LogonType><RunLevel>LeastPrivilege</RunLevel></Principal></Principals>" +
            "<Settings><MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy><DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries><StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>" +
            "<StartWhenAvailable>true</StartWhenAvailable><ExecutionTimeLimit>PT10M</ExecutionTimeLimit></Settings>" +
            "<Actions Context=\"A\"><Exec><Command>" + SecurityElement.Escape(exe) + "</Command><Arguments>--erinnern</Arguments></Exec></Actions></Task>";
        string file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, xml, System.Text.Encoding.Unicode);
            if (Tasks("/Create /F /TN \"" + TaskName + "\" /XML \"" + file + "\"", out o) != 0) throw new InvalidOperationException("Windows hat die Aufgabe nicht angelegt.");
        }
        finally { File.Delete(file); }
    }

    // Laufwerke, vor denen heute noch nicht gewarnt wurde.
    public static List<string> Due()
    {
        var told = new HashSet<string>(Journal.All().Where(e => e.Kind == "erinnert" && e.Time.Date == DateTime.Today).Select(e => e.Name));
        var list = new List<string>();
        foreach (DriveInfo d in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
            if (AlmostFull(d.TotalSize, d.AvailableFreeSpace) && !told.Contains(d.Name))
            {
                list.Add(d.Name.TrimEnd('\\') + " hat nur noch " + Core.Size(d.AvailableFreeSpace) + " frei.");
                Journal.Add("erinnert", d.Name, d.AvailableFreeSpace);
            }
        return list;
    }

    public static void Run(string exe)
    {
        Journal.NoteDrives();
        List<string> due = Due();
        if (due.Count > 0) Notify(due, exe);
    }

    public static void Notify(List<string> lines, string exe)
    {
        using (var icon = new System.Windows.Forms.NotifyIcon { Icon = System.Drawing.Icon.ExtractAssociatedIcon(exe), Text = "PC-Aufräumer", Visible = true })
        using (var timer = new System.Windows.Forms.Timer { Interval = 60000 })
        {
            EventHandler open = (s, e) => { Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true }); System.Windows.Forms.Application.ExitThread(); };
            icon.BalloonTipClicked += open;
            icon.Click += open;
            timer.Tick += (s, e) => System.Windows.Forms.Application.ExitThread();
            timer.Start();
            icon.ShowBalloonTip(20000, "Laufwerk fast voll", string.Join("\n", lines) + "\nKlicke hier, um aufzuräumen.", System.Windows.Forms.ToolTipIcon.Warning);
            System.Windows.Forms.Application.Run();
        }
    }
}

public partial class App
{
    // Nach einer Änderung zeigt die Seite beim nächsten Öffnen wieder den neuen Stand.
    static void Stale(Page p) { p.Scanned = p.Tried = false; }

    async Task ScanHistory()
    {
        string summary = null;
        history.Rows = await Task.Run(() => Journal.Rows(out summary));
        history.Scanned = true;
        history.Status = summary;
    }

    async void SetUpReminder()
    {
        var box = Get<CheckBox>("Remind");
        box.IsEnabled = false;
        bool on = false;
        try
        {
            on = await Task.Run(() =>
            {
                Journal.NoteDrives();
                bool active = Reminder.IsOn;
                if (active) Reminder.Set(true, Exe);   // falls die App inzwischen woanders liegt
                return active;
            });
        }
        catch (Exception) { on = true; }   // Aufgabe gibt es, ließ sich nur nicht auffrischen
        box.IsChecked = on;
        box.IsEnabled = true;
        box.Click += async (s, e) =>
        {
            bool want = box.IsChecked == true;
            box.IsEnabled = false;
            string problem = null;
            try { await Task.Run(() => Reminder.Set(want, Exe)); }
            catch (Exception ex) { problem = ex.Message; }
            box.IsEnabled = true;
            if (problem == null) return;
            box.IsChecked = !want;
            if (answer == null) await Ask("Das hat nicht geklappt", problem, null, "Verstanden");
        };
    }
}
