// Findet Programme, die das Löschen blockieren, und schließt sie auf Wunsch: erst normal, dann erzwungen.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

public static class Locks
{
    [StructLayout(LayoutKind.Sequential)]
    struct UniqueProcess { public int Id; public System.Runtime.InteropServices.ComTypes.FILETIME Start; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct ProcessEntry
    {
        public UniqueProcess Process;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string AppName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string ServiceName;
        public int Type; public uint Status, Session;
        [MarshalAs(UnmanagedType.Bool)] public bool Restartable;
    }

    // Der „Restart Manager“ von Windows weiß, welche Programme eine Datei geöffnet haben.
    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)] static extern int RmStartSession(out uint session, int flags, StringBuilder key);
    [DllImport("rstrtmgr.dll")] static extern int RmEndSession(uint session);
    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    static extern int RmRegisterResources(uint session, uint fileCount, string[] files, uint appCount, IntPtr apps, uint serviceCount, IntPtr services);
    [DllImport("rstrtmgr.dll")] static extern int RmGetList(uint session, out uint needed, ref uint count, [In, Out] ProcessEntry[] list, out uint reasons);

    [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(int access, bool inherit, int id);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageNameW(IntPtr h, int flags, StringBuilder name, ref int size);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr CreateFileW(string name, uint access, FileShare share, IntPtr security, FileMode mode, uint flags, IntPtr template);

    // Würde Windows beim Löschen „wird verwendet“ melden? Fragt nur nach, ändert nichts.
    public static bool InUse(string path)
    {
        return new[] { path }.Concat(Directory.Exists(path) ? Core.FilesIn(new[] { path }).Take(5000) : new string[0]).Any(f =>
        {
            IntPtr h = CreateFileW(f, 0x10000, FileShare.ReadWrite | FileShare.Delete, IntPtr.Zero, FileMode.Open, 0x02200000, IntPtr.Zero);
            if (h == new IntPtr(-1)) return Marshal.GetLastWin32Error() == 32;
            CloseHandle(h);
            return false;
        });
    }

    // Ohne diese läuft Windows nicht richtig weiter, sie werden nie beendet.
    static readonly HashSet<string> System_ = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
        "System", "Idle", "Registry", "csrss", "wininit", "winlogon", "services", "lsass", "smss", "svchost", "dwm", "explorer", "fontdrvhost", "sihost" };

    public static bool CanClose(Process p)
    {
        try { return p.Id != Process.GetCurrentProcess().Id && p.SessionId != 0 && !System_.Contains(p.ProcessName); }
        catch (Exception) { return false; }   // inzwischen beendet
    }

    static string ImagePath(int id)
    {
        IntPtr h = OpenProcess(0x1000, false, id);
        if (h == IntPtr.Zero) return "";
        var name = new StringBuilder(1024);
        int size = name.Capacity;
        bool ok = QueryFullProcessImageNameW(h, 0, name, ref size);
        CloseHandle(h);
        return ok ? name.ToString() : "";
    }

    public static List<Process> StartedFrom(string[] paths)
    {
        return Process.GetProcesses().Where(p =>
        {
            string image = ImagePath(p.Id);
            return image != "" && paths.Any(x => Core.IsSameOrUnder(image, x));
        }).ToList();
    }

    // Alle Prozesse, die aus diesen Dateien oder Ordnern gestartet wurden oder etwas darin geöffnet haben.
    public static List<Process> Find(string[] paths)
    {
        var ids = new HashSet<int>(StartedFrom(paths).Select(p => p.Id));
        // Bei riesigen Ordnern reicht eine Stichprobe, sonst dauert die Suche zu lange.
        string[] files = paths.Where(File.Exists).Concat(Core.FilesIn(paths.Where(Directory.Exists))).Take(5000).ToArray();
        uint session;
        if (files.Length > 0 && RmStartSession(out session, 0, new StringBuilder(64)) == 0)
        {
            try
            {
                if (RmRegisterResources(session, (uint)files.Length, files, 0, IntPtr.Zero, 0, IntPtr.Zero) == 0)
                {
                    uint needed, count = 0, reasons;
                    var list = new ProcessEntry[0];
                    int result;
                    while ((result = RmGetList(session, out needed, ref count, list, out reasons)) == 234)   // mehr Einträge als Platz
                    {
                        count = needed + 4;
                        list = new ProcessEntry[count];
                    }
                    if (result == 0) for (int i = 0; i < count; i++) ids.Add(list[i].Process.Id);
                }
            }
            finally { RmEndSession(session); }
        }
        ids.Remove(Process.GetCurrentProcess().Id);
        var found = new List<Process>();
        foreach (int id in ids)
            try { found.Add(Process.GetProcessById(id)); }
            catch (ArgumentException) { }   // inzwischen beendet
        return found;
    }

    public static string Names(IEnumerable<Process> processes)
    {
        var names = new List<string>();
        foreach (Process p in processes)
        {
            string name = "";
            try
            {
                string image = ImagePath(p.Id);
                if (image != "") name = FileVersionInfo.GetVersionInfo(image).FileDescription ?? "";
                if (name.Trim() == "") name = p.ProcessName;
            }
            catch (Exception) { }
            if (name != "") names.Add(name.Trim());
        }
        return string.Join("\n", names.GroupBy(n => n).OrderBy(g => g.Key).Select(g => g.Key + (g.Count() > 1 ? " (" + g.Count() + " Prozesse)" : "")));
    }

    // Wie ein Klick auf das X: Programme können noch nach dem Speichern fragen.
    public static bool CloseWindows(List<Process> processes)
    {
        bool any = false;
        foreach (Process p in processes)
            try { p.Refresh(); if (p.MainWindowHandle != IntPtr.Zero) any |= p.CloseMainWindow(); }
            catch (Exception) { }
        return any;
    }

    public static void Kill(List<Process> processes)
    {
        foreach (Process p in processes.Where(CanClose))
            try { p.Kill(); }
            catch (Win32Exception) { }             // höhere Rechte oder schon dabei, sich zu beenden
            catch (InvalidOperationException) { }  // inzwischen beendet
    }
}

public partial class App
{
    // Schließt, was find liefert. find wird immer neu gefragt, weil manche Programme weitere Prozesse starten.
    async Task<bool> CloseAll(Func<List<Process>> find)
    {
        Func<List<Process>> open = () => find().Where(Locks.CanClose).ToList();
        Busy("Schließe Programme …");
        List<Process> left = await Task.Run(open);
        for (int i = 0; i < 8 && left.Count > 0; i++)
        {
            List<Process> now = left;
            if (!await Task.Run(() => Locks.CloseWindows(now)) && i > 1) break;   // nur noch Prozesse ohne Fenster
            await Task.Delay(1000);
            left = await Task.Run(open);
        }
        if (left.Count == 0) return true;

        if (!await Ask("Schließen erzwingen?", Locks.Names(left) + "\n\nDas läuft noch im Hintergrund oder wartet auf eine Antwort. Beim Erzwingen geht verloren, was du dort noch nicht gespeichert hast.",
            "Schließen erzwingen", "Abbrechen")) return false;
        for (int i = 0; i < 5 && left.Count > 0; i++)
        {
            List<Process> now = left;
            await Task.Run(() => Locks.Kill(now));
            await Task.Delay(700);
            left = await Task.Run(open);
        }
        if (left.Count == 0) return true;
        await Ask("Ließ sich nicht schließen", Locks.Names(left) + (admin ? "" : "\n\nStarte den PC-Aufräumer als Administrator und versuche es noch einmal."), null, "Verstanden");
        return false;
    }

    // Offene Programme beim Datenmüll. Liefert die Punkte, die aufgeräumt werden dürfen, null = abgebrochen.
    async Task<List<Category>> CloseForJunk(List<Category> chosen)
    {
        var open = chosen.Where(c => c.Blocked).ToList();
        if (open.Count == 0) return chosen;
        Func<List<Process>> find = () => open.SelectMany(c => Process.GetProcessesByName(c.Process)).ToList();
        int choice = await Choose("Diese Programme sind noch offen", Locks.Names(find()) + "\n\nSpeichere vorher, woran du darin arbeitest. Beim Überspringen bleiben sie offen und ihr Zwischenspeicher bleibt liegen.",
            "Schließen und aufräumen", "Überspringen", "Abbrechen");
        if (choice == 0) return null;
        if (choice == 1 && await CloseAll(find))
            foreach (Category c in open)
            {
                Busy("Prüfe: " + c.Name + " …");
                c.Scan = await Task.Run(() => Core.Scan(c.Roots, c.MinAgeDays));
            }
        return chosen.Where(c => !c.Blocked).ToList();
    }

    // Verschiebt in den Papierkorb und hilft, wenn etwas noch benutzt wird.
    async Task MoveToBin(List<Row> chosen)
    {
        List<Row> rest = chosen;
        while (rest.Count > 0)
        {
            string[] paths = rest.Select(r => r.Path).ToArray();
            Func<List<Process>> find = () => Locks.Find(paths);
            Busy("Prüfe, ob etwas davon benutzt wird …");
            List<Process> users = (await Task.Run(find)).Where(Locks.CanClose).ToList();
            if (users.Count > 0)
            {
                int choice = await Choose("Wird gerade benutzt", Locks.Names(users) + "\n\nSolange das offen ist, klappt das Löschen oft nicht. Speichere vorher, woran du darin arbeitest.",
                    "Schließen und löschen", "Trotzdem versuchen", "Abbrechen");
                if (choice == 0 || choice == 1 && !await CloseAll(find)) return;
            }
            Busy("Verschiebe in den Papierkorb …");
            // Gesperrtes gar nicht erst übergeben, sonst hält ein eigenes Windows-Fenster die App an.
            string[] free = await Task.Run(() => paths.Where(x => !Locks.InUse(x)).ToArray());
            if (free.Length > 0) Shell.ToRecycleBin(new System.Windows.Interop.WindowInteropHelper(win).Handle, free);
            rest = rest.Where(r => Exists(r.Path)).ToList();
            if (rest.Count == 0) return;

            string still = Locks.Names(await Task.Run(find));
            if (!await Ask(rest.Count == 1 ? "1 Eintrag ließ sich nicht löschen" : rest.Count + " Einträge ließen sich nicht löschen",
                string.Join("\n", rest.Take(10).Select(r => r.Title)) + (still != "" ? "\n\nWird noch benutzt von:\n" + still : admin ? "" : "\n\nVielleicht fehlen Administratorrechte."),
                "Erneut versuchen", "Fertig")) return;
        }
    }
}
