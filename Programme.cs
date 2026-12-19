// Die Seite „Programme“: installierte Programme mit Größe, Deinstallieren und übrig gebliebene Ordner.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

public class InstalledProgram
{
    const string Uninstall = @"Software\Microsoft\Windows\CurrentVersion\Uninstall";
    public string Name, Version, Publisher, Location, Command, Key;
    public RegistryHive Hive;
    public RegistryView View;
    public DateTime Installed;
    public long Bytes;

    public static List<InstalledProgram> All()
    {
        var list = new List<InstalledProgram>();
        Read(list, RegistryHive.LocalMachine, RegistryView.Registry64);
        Read(list, RegistryHive.LocalMachine, RegistryView.Registry32);
        Read(list, RegistryHive.CurrentUser, RegistryView.Registry64);
        return list.GroupBy(p => p.Name + "|" + p.Version + "|" + p.Command).Select(g => g.First()).ToList();
    }

    static void Read(List<InstalledProgram> list, RegistryHive hive, RegistryView view)
    {
        using (RegistryKey root = RegistryKey.OpenBaseKey(hive, view))
        using (RegistryKey all = root.OpenSubKey(Uninstall))
        {
            if (all == null) return;
            foreach (string id in all.GetSubKeyNames())
                try
                {
                    using (RegistryKey k = all.OpenSubKey(id))
                    {
                        Func<string, string> text = n => Convert.ToString(k.GetValue(n)).Trim();
                        Func<string, bool> on = n => text(n) == "1";
                        // Dieselben Einträge lässt auch Windows in seiner Liste weg: Bausteine, Updates, nicht Entfernbares.
                        if (text("DisplayName") == "" || text("UninstallString") == "" || on("SystemComponent") || on("NoRemove") || text("ParentKeyName") != "") continue;
                        var p = new InstalledProgram { Name = text("DisplayName"), Version = text("DisplayVersion"), Publisher = text("Publisher"), Hive = hive, View = view, Key = Uninstall + "\\" + id };
                        p.Command = on("WindowsInstaller") && Regex.IsMatch(id, @"^\{[0-9A-Fa-f-]{36}\}$") ? "msiexec.exe /X" + id : text("UninstallString");
                        p.Location = text("InstallLocation").Trim('"').TrimEnd('\\');
                        DateTime.TryParseExact(text("InstallDate"), "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out p.Installed);
                        long kb;
                        if (long.TryParse(text("EstimatedSize"), out kb) && kb > 0) p.Bytes = kb * 1024;
                        list.Add(p);
                    }
                }
                catch (Exception) { }   // Eintrag nicht lesbar
        }
    }

    public bool StillInstalled
    {
        get { using (RegistryKey root = RegistryKey.OpenBaseKey(Hive, View)) using (RegistryKey k = root.OpenSubKey(Key)) return k != null; }
    }

    // Trennt Programm und Angaben, auch wenn der Pfad Leerzeichen hat und nicht in Anführungszeichen steht.
    public static string[] Split(string command)
    {
        command = Environment.ExpandEnvironmentVariables(command.Trim());
        Match m = Regex.Match(command, "^\"([^\"]+)\"\\s*(.*)$", RegexOptions.Singleline);
        if (!m.Success) m = Regex.Match(command, @"^(.+?\.(?:exe|cmd|bat|com))(?:\s+(.*))?$", RegexOptions.IgnoreCase | RegexOptions.Singleline);
        if (!m.Success) m = Regex.Match(command, @"^(\S+)\s*(.*)$", RegexOptions.Singleline);
        string file = m.Groups[1].Value, args = m.Groups[2].Value;
        // „/I“ würde bei Windows-Installer-Paketen nur das Reparaturmenü öffnen.
        if (Path.GetFileNameWithoutExtension(file).Equals("msiexec", StringComparison.OrdinalIgnoreCase)) args = Regex.Replace(args, @"/I\s*(?=\{)", "/X", RegexOptions.IgnoreCase);
        return new[] { file, args };
    }

    static string Folder(Environment.SpecialFolder f) { return Environment.GetFolderPath(f); }

    // Nur Ordner, die ganz zu einem Programm gehören können: keine Laufwerke, Sammelordner oder persönlichen Ordner.
    public static bool IsOwnFolder(string path)
    {
        try
        {
            if (string.IsNullOrEmpty(path) || !Path.IsPathRooted(path) || !Directory.Exists(path) || Path.GetDirectoryName(Path.GetFullPath(path).TrimEnd('\\')) == null) return false;
            path = Path.GetFullPath(path);
            if (Core.IsGameLibrary(path)) return false;
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0 || Core.IsSameOrUnder(path, Folder(Environment.SpecialFolder.Windows))) return false;
            return !new[] { Folder(Environment.SpecialFolder.Windows), Folder(Environment.SpecialFolder.ProgramFiles), Folder(Environment.SpecialFolder.ProgramFilesX86),
                Folder(Environment.SpecialFolder.CommonProgramFiles), Folder(Environment.SpecialFolder.CommonProgramFilesX86), Folder(Environment.SpecialFolder.CommonApplicationData),
                Folder(Environment.SpecialFolder.UserProfile), Folder(Environment.SpecialFolder.ApplicationData), Folder(Environment.SpecialFolder.LocalApplicationData),
                Path.Combine(Folder(Environment.SpecialFolder.LocalApplicationData), "Programs"), Path.Combine(Folder(Environment.SpecialFolder.LocalApplicationData), "Packages"),
                AppDomain.CurrentDomain.BaseDirectory }
                .Concat(Shell.PersonalFolders()).Any(f => !string.IsNullOrEmpty(f) && Core.IsSameOrUnder(f, path));
        }
        catch (Exception) { return false; }
    }

    // „Beispiel 2.1 (64-bit)“ → „Beispiel“
    public static string PlainName(string name)
    {
        name = Regex.Replace(name, @"\(.*?\)|\b(x64|x86|64-bit|32-bit)\b|\b[vV]?\d+(\.\d+)+\b", " ");
        return Regex.Replace(name, @"\s+", " ").Trim(' ', '-', ',');
    }

    // Namen, unter denen viele Programme gemeinsam etwas ablegen.
    static readonly HashSet<string> Shared = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
        "Microsoft", "Windows", "Google", "Mozilla", "Adobe", "Intel", "AMD", "NVIDIA", "NVIDIA Corporation", "Apple", "Apple Computer", "Temp", "Programs", "Packages", "Package Cache", "Common Files", "Python", "Java", "Oracle" };

    // Was nach dem Deinstallieren übrig ist: der eigene Programmordner und Ordner mit genau dem Namen des Programms.
    public static List<string> Leftovers(InstalledProgram gone, List<InstalledProgram> others)
    {
        var found = new List<string>();
        if (IsOwnFolder(gone.Location)) found.Add(Path.GetFullPath(gone.Location));
        string name = PlainName(gone.Name);
        if (name.Length >= 3 && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && !Shared.Contains(name) && !others.Any(o => PlainName(o.Name).Equals(name, StringComparison.OrdinalIgnoreCase)))
        {
            string maker = gone.Publisher != "" && gone.Publisher.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 ? gone.Publisher.TrimEnd('.', ' ') : null;
            foreach (Environment.SpecialFolder f in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.CommonApplicationData,
                Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolder.ApplicationData })
            {
                found.Add(Path.Combine(Folder(f), name));
                if (!string.IsNullOrEmpty(maker)) found.Add(Path.Combine(Folder(f), maker, name));
            }
        }
        // Nichts anbieten, worin noch ein anderes Programm wohnt.
        found = found.Where(IsOwnFolder).Where(f => !others.Any(o => !string.IsNullOrEmpty(o.Location) && Core.IsSameOrUnder(o.Location, f))).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return found.Where(f => !found.Any(o => o != f && Core.IsSameOrUnder(f, o))).ToList();
    }
}

public partial class App
{
    static long FolderSize(string path, CancellationToken token)
    {
        var scan = new TreeScan();
        Core.ScanTree(scan, "", new[] { path }, token);
        return scan.Root.Bytes;
    }

    async Task ScanApps()
    {
        List<InstalledProgram> all = await Cancellable("Suche Programme …", t =>
        {
            List<InstalledProgram> list = InstalledProgram.All();
            foreach (InstalledProgram p in list)
                if (InstalledProgram.IsOwnFolder(p.Location)) p.Bytes = Math.Max(p.Bytes, FolderSize(p.Location, t));
            return list;
        });
        apps.Rows = all.Select(p => new Row { Title = p.Name, Bytes = p.Bytes, Right = p.Bytes > 0 ? Core.Size(p.Bytes) : "–", Date = p.Installed, Tag = p, Button = "Deinstallieren",
            Sub = string.Join("  ·  ", new[] { p.Publisher, p.Version, p.Installed > DateTime.MinValue ? "installiert " + p.Installed.ToString("dd.MM.yyyy") : "" }.Where(s => s != "")) }).ToList();
        apps.Scanned = true;
        apps.Status = apps.Rows.Count + " Programme. Bei „–“ verrät das Programm seine Größe nicht.";
    }

    async Task Uninstall(InstalledProgram p)
    {
        if (!await Ask(p.Name + " deinstallieren?", "Das startet das Deinstallationsprogramm von " + p.Name + ". Manche fragen noch einmal nach, andere legen sofort los.\n\nDanach zeige ich dir, ob Ordner übrig geblieben sind.", "Deinstallieren", "Abbrechen")) return;
        if (InstalledProgram.IsOwnFolder(p.Location))
        {
            Func<List<Process>> find = () => Locks.StartedFrom(new[] { p.Location });
            List<Process> open = (await Task.Run(find)).Where(Locks.CanClose).ToList();
            if (open.Count > 0)
            {
                int choice = await Choose("Das Programm läuft noch", Locks.Names(open) + "\n\nSpeichere vorher, woran du darin arbeitest.", "Schließen und weiter", "Trotzdem weiter", "Abbrechen");
                if (choice == 0 || choice == 1 && !await CloseAll(find)) return;
            }
        }

        string[] command = InstalledProgram.Split(p.Command);
        try { using (Process.Start(new ProcessStartInfo(command[0], command[1]) { UseShellExecute = true })) { } }
        catch (Win32Exception ex)
        {
            apps.Status = ex.NativeErrorCode == 1223 ? "Abgebrochen." : "Das Deinstallationsprogramm von " + p.Name + " ließ sich nicht starten: " + ex.Message;
            return;
        }
        // Viele Deinstallationsprogramme starten sich selbst neu. Verlässlich ist nur, dass der Eintrag in Windows verschwindet.
        try
        {
            await Cancellable("Warte, bis " + p.Name + " entfernt ist. Hast du dort abgebrochen? Dann klicke hier auch auf „Abbrechen“.", t =>
            {
                while (p.StillInstalled) { t.ThrowIfCancellationRequested(); Thread.Sleep(500); }
                return true;
            });
        }
        catch (OperationCanceledException) { }
        if (p.StillInstalled) { apps.Status = p.Name + " ist noch installiert."; return; }

        Journal.Add("deinstalliert", p.Name, p.Bytes);
        Stale(history); Stale(auto);
        Busy("Suche übrig gebliebene Ordner …");
        await Task.Delay(1500);   // Das Deinstallationsprogramm räumt oft noch kurz auf.
        List<Row> rest = await Task.Run(() => InstalledProgram.Leftovers(p, InstalledProgram.All()).Select(f =>
        {
            long size = FolderSize(f, CancellationToken.None);
            return new Row { Title = f, Path = f, IsFolder = true, Bytes = size, Right = Core.Size(size) };
        }).ToList());
        string end = p.Name + " ist deinstalliert.";
        if (rest.Count > 0)
        {
            if (await Ask("Übrig geblieben", string.Join("\n", rest.Select(r => r.Title + " (" + r.Right + ")")) + "\n\nDarin können Einstellungen oder Spielstände liegen. Behalte sie, wenn du " + p.Name + " noch einmal installieren willst.",
                "In den Papierkorb", "Behalten"))
            {
                await MoveToBin(rest);
                end += " " + rest.Count(r => !Exists(r.Path)) + " von " + rest.Count + " übrigen Ordnern liegen im Papierkorb.";
                Stale(bin);
            }
            else end += " Die übrigen Ordner sind geblieben.";
        }
        else end += " Es sind keine Ordner übrig geblieben.";
        await ScanApps();
        apps.Status = end;
    }
}
