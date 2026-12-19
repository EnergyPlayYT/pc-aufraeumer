// Die Seite „Leere Ordner“ und der Filter „älter als 1 Jahr“ bei großen Dateien.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

public static partial class Core
{
    // Ordner, in denen auch in allen Unterordnern keine einzige Datei liegt. Gemeldet wird jeweils nur der oberste.
    public static List<string> FindEmpty(IEnumerable<string> roots, CancellationToken token)
    {
        var found = new List<string>();
        foreach (string r in roots.Where(r => !string.IsNullOrEmpty(r) && Directory.Exists(r))) IsEmptyTree(new DirectoryInfo(r), true, found, token);
        return found.Distinct(StringComparer.OrdinalIgnoreCase).Where(f => !IsProtected(f)).OrderBy(f => f, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    static bool IsEmptyTree(DirectoryInfo dir, bool root, List<string> found, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        FileSystemInfo[] entries;
        try { entries = dir.GetFileSystemInfos(); }
        catch (Exception) { return false; }   // nicht lesbar, also nicht nachweislich leer
        // Programme und Projekte brauchen manchmal auch leere Ordner.
        if (!root && entries.Any(e => e.Name == ".git" || e.Name.Equals("package.json", StringComparison.OrdinalIgnoreCase)
            || e.Extension.Equals(".dll", StringComparison.OrdinalIgnoreCase) || e.Extension.Equals(".exe", StringComparison.OrdinalIgnoreCase))) return false;
        bool empty = true;
        var emptyDirs = new List<string>();
        foreach (FileSystemInfo e in entries)
        {
            var d = e as DirectoryInfo;
            bool skip = d == null || IsLink(d) || IsCloudOnly(d) || d.Name.StartsWith(".") || d.Name.StartsWith("$") || ProjectDirs.Contains(d.Name) || GameDirs.Contains(d.Name)
                || (d.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0 || dir.Parent == null && SystemDirs.Contains(d.Name);
            if (!skip && IsEmptyTree(d, false, found, token)) emptyDirs.Add(d.FullName);
            else empty = false;
        }
        if (empty && !root) return true;
        found.AddRange(emptyDirs);
        return false;
    }

    // Entfernt nur, was wirklich leer ist: Windows lehnt das Löschen ab, sobald eine Datei darin liegt.
    public static bool RemoveEmpty(string path)
    {
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return false;
            foreach (string d in Directory.GetDirectories(path)) if (!RemoveEmpty(d)) return false;
            Directory.Delete(path, false);
            return true;
        }
        catch (Exception) { return false; }
    }

    // Wann zuletzt geöffnet wurde, zählt bewusst nicht: Virenscanner lesen alles mit und verfälschen diese Angabe.
    public static DateTime LastChange(FileInfo f) { return f.LastWriteTime > f.CreationTime ? f.LastWriteTime : f.CreationTime; }
}

public partial class App
{
    List<Row> allBig = new List<Row>();
    bool onlyOld;

    void ShowBig()
    {
        foreach (Row r in allBig) r.SetQuiet(false);   // nichts Unsichtbares ausgewählt lassen
        big.Rows = !onlyOld ? allBig : allBig.Where(r => !r.OfProgram && Core.LastChange((FileInfo)r.Tag) < DateTime.Now.AddYears(-1)).ToList();
        big.ExtraText = onlyOld ? "Alle zeigen" : "Älter als 1 Jahr";
        big.Empty = onlyOld ? "Keine großen Dateien, die älter als ein Jahr sind." : "Keine Dateien ab 100 MB gefunden.";
        big.Status = big.Rows.Count + " Dateien, zusammen " + Core.Size(big.Rows.Sum(r => r.Bytes)) + "." +
            (onlyOld ? " Seit über einem Jahr unverändert auf diesem PC, ohne Programme und Spiele. Ob du sie seitdem geöffnet hast, weiß Windows nicht zuverlässig." : "");
    }

    void ToggleOld() { onlyOld = !onlyOld; ShowBig(); Render(); }

    async Task ScanEmpty()
    {
        string[] roots = SearchRoots();
        List<string> found = await Cancellable("Suche leere Ordner …", t => Core.FindEmpty(roots, t));
        empty.Rows = found.Select(f => new Row { Title = Path.GetFileName(f), Sub = Path.GetDirectoryName(f), Path = f, IsFolder = true, Button = "Zeigen", Changed = OnPick }).ToList();
        empty.Scanned = true;
        empty.Empty = "Keine leeren Ordner gefunden.";
        empty.Status = empty.Rows.Count.ToString("N0") + " leere Ordner.";
    }

    void SelectEmpty()
    {
        bool on = empty.Rows.Any(r => !r.Checked);
        foreach (Row r in empty.Rows) r.SetQuiet(on);
        RenderFooter();
    }

    async Task DeleteEmpty()
    {
        var chosen = empty.Rows.Where(r => r.Checked).ToList();
        if (!await Ask(chosen.Count == 1 ? "1 leeren Ordner entfernen?" : chosen.Count.ToString("N0") + " leere Ordner entfernen?",
            string.Join("\n", chosen.Take(10).Select(r => r.Path)) + (chosen.Count > 10 ? "\n… und " + (chosen.Count - 10) + " weitere" : "") +
            "\n\nEs geht keine Datei verloren: Liegt inzwischen doch etwas darin, bleibt der Ordner stehen. Manche Programme legen ihre leeren Ordner später neu an.", "Entfernen", "Abbrechen")) return;
        Busy("Entferne leere Ordner …");
        int done = await Task.Run(() => chosen.Count(r => Core.RemoveEmpty(r.Path)));
        await ScanEmpty();
        empty.Status = done + " von " + chosen.Count + " leeren Ordnern entfernt.";
    }
}
