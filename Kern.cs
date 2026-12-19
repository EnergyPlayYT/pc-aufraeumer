// Alles, was sucht, misst und löscht. Die Oberfläche steht in Oberflaeche.cs und Fenster.xaml.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Threading;
using Microsoft.Win32;

public class ScanResult
{
    public List<FileInfo> Files = new List<FileInfo>();
    public List<string> Dirs = new List<string>();   // Elternordner stehen vor ihren Unterordnern
    public long Bytes;
    public long Count;
}

public class CleanResult
{
    public long Bytes;
    public int Deleted;
    public int Skipped;
}

public static partial class Core
{
    const int RecallOnOpen = 0x40000, RecallOnDataAccess = 0x400000;

    // Verknüpfte Ordner (Junctions/Symlinks) werden nie betreten: ihr Ziel liegt woanders.
    static bool IsLink(FileSystemInfo f)
    {
        return (f.Attributes & FileAttributes.ReparsePoint) != 0;
    }

    static bool IsCloudOnly(FileSystemInfo f)
    {
        int a = (int)f.Attributes;
        return (a & (RecallOnOpen | RecallOnDataAccess | (int)FileAttributes.Offline)) != 0;
    }

    // Auch das Erstelldatum zählt: entpackte Dateien tragen oft ein altes Änderungsdatum.
    static bool IsOlder(FileSystemInfo f, DateTime cutoff)
    {
        return f.LastWriteTimeUtc < cutoff && f.CreationTimeUtc < cutoff;
    }

    public static ScanResult Scan(IEnumerable<string> roots, int minAgeDays)
    {
        var result = new ScanResult();
        DateTime cutoff = DateTime.UtcNow.AddDays(-minAgeDays);
        foreach (string root in roots)
        {
            var start = new DirectoryInfo(root);
            if (!start.Exists || IsLink(start)) continue;
            var stack = new Stack<DirectoryInfo>();
            stack.Push(start);
            while (stack.Count > 0)
            {
                FileSystemInfo[] entries;
                try { entries = stack.Pop().GetFileSystemInfos(); }
                catch (Exception) { continue; }   // kein Zugriff
                foreach (FileSystemInfo e in entries)
                {
                    try
                    {
                        if (IsLink(e)) continue;
                        var dir = e as DirectoryInfo;
                        if (dir != null)
                        {
                            if (IsOlder(dir, cutoff)) result.Dirs.Add(dir.FullName);
                            stack.Push(dir);
                            continue;
                        }
                        if (!IsOlder(e, cutoff)) continue;
                        var file = (FileInfo)e;
                        result.Bytes += file.Length;
                        result.Files.Add(file);
                    }
                    catch (Exception) { }
                }
            }
        }
        result.Count = result.Files.Count;
        return result;
    }

    public static CleanResult Clean(ScanResult scan, int minAgeDays)
    {
        var result = new CleanResult();
        DateTime cutoff = DateTime.UtcNow.AddDays(-minAgeDays);
        foreach (FileInfo f in scan.Files)
        {
            try
            {
                f.Refresh();
                if (!f.Exists) continue;
                if (!IsOlder(f, cutoff)) { result.Skipped++; continue; }   // seit der Analyse geändert
                long size = f.Length;
                f.Delete();
                result.Bytes += size;
                result.Deleted++;
            }
            catch (Exception) { result.Skipped++; }   // in Benutzung oder geschützt
        }
        for (int i = scan.Dirs.Count - 1; i >= 0; i--)
        {
            try { Directory.Delete(scan.Dirs[i], false); }   // entfernt nur leere Ordner
            catch (Exception) { }
        }
        return result;
    }

    static readonly HashSet<string> ProjectDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "node_modules", "dist", "build", "bin", "obj" };
    static readonly HashSet<string> GameDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "steamapps", "Epic Games", "XboxGames", "Riot Games", "GOG Games", "Ubisoft", "EA Games", "Battle.net", "Rockstar Games" };
    // Darin liegen mehrere Spiele, der Ordner gehört also nicht einem Programm allein.
    public static bool IsGameLibrary(string path) { return GameDirs.Contains(Path.GetFileName(path.TrimEnd('\\'))); }
    public static bool InGameFolder(string path) { return path.Split('\\').Any(GameDirs.Contains); }
    // Ordner direkt auf einem Laufwerk, die Windows oder installierten Programmen gehören.
    static readonly HashSet<string> SystemDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
        "Windows", "Windows.old", "Program Files", "Program Files (x86)", "ProgramData", "WindowsApps", "WpSystem", "System Volume Information", "Recovery" };
    static readonly HashSet<string> PersonalTypes = new HashSet<string>((
        ".jpg .jpeg .png .heic .webp .gif .bmp .tif .tiff .raw .cr2 .nef .arw .dng .psd " +
        ".mp4 .mov .mkv .avi .wmv .webm .m4v .mp3 .wav .flac .m4a .ogg .aac " +
        ".pdf .doc .docx .xls .xlsx .ppt .pptx .odt .ods .txt .csv .epub " +
        ".zip .rar .7z .iso .exe .msi .apk").Split(' '), StringComparer.OrdinalIgnoreCase);

    // Liefert alle Dateien, die wirklich auf der Platte liegen (keine reinen Cloud-Dateien).
    static IEnumerable<FileInfo> Walk(IEnumerable<string> roots, CancellationToken token, bool skipPrograms)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var stack = new Stack<DirectoryInfo>();
        foreach (string r in roots)
            if (!string.IsNullOrEmpty(r) && Directory.Exists(r)) stack.Push(new DirectoryInfo(r));
        while (stack.Count > 0)
        {
            token.ThrowIfCancellationRequested();
            DirectoryInfo current = stack.Pop();
            if (!seen.Add(current.FullName)) continue;
            var files = new List<FileInfo>();
            var dirs = new List<DirectoryInfo>();
            try
            {
                foreach (FileSystemInfo e in current.GetFileSystemInfos())
                {
                    if (IsCloudOnly(e)) continue;
                    var dir = e as DirectoryInfo;
                    if (dir == null) files.Add((FileInfo)e);
                    else if (!IsLink(dir)) dirs.Add(dir);
                }
            }
            catch (Exception) { continue; }   // kein Zugriff
            if (current.Parent == null) dirs.RemoveAll(d => SystemDirs.Contains(d.Name) || d.Name.StartsWith("$"));
            if (skipPrograms)
            {
                // Programme und Projekte brauchen ihre Kopien, deshalb zählen sie nicht als Duplikate.
                // Die Hauptordner selbst nie auslassen: In „Downloads“ liegt leicht mal eine einzelne DLL.
                bool isRoot = roots.Any(r => r != null && r.TrimEnd('\\').Equals(current.FullName.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase));
                if (!isRoot && (dirs.Any(d => d.Name == ".git") || files.Any(f => f.Name.Equals("package.json", StringComparison.OrdinalIgnoreCase)
                    || f.Extension.Equals(".dll", StringComparison.OrdinalIgnoreCase)))) continue;
                dirs.RemoveAll(d => d.Name.StartsWith(".") || ProjectDirs.Contains(d.Name) || GameDirs.Contains(d.Name) || (d.Attributes & FileAttributes.Hidden) != 0);
                files.RemoveAll(f => !PersonalTypes.Contains(f.Extension));
            }
            foreach (DirectoryInfo d in dirs) stack.Push(d);
            foreach (FileInfo f in files) yield return f;
        }
    }

    public static IEnumerable<string> FilesIn(IEnumerable<string> folders)
    {
        return Walk(folders, CancellationToken.None, false).Select(f => f.FullName);
    }

    public static List<FileInfo> FindBig(IEnumerable<string> roots, long minBytes, CancellationToken token)
    {
        return Walk(roots, token, false).Where(f => f.Length >= minBytes && SizeOnDisk(f) >= minBytes).OrderByDescending(f => SizeOnDisk(f)).ToList();
    }

    // Wahr, wenn der Ordner oder einer darüber (bis zum durchsuchten Hauptordner) nach Programm oder Spiel aussieht.
    public static bool BelongsToProgram(DirectoryInfo dir, string[] roots, Dictionary<string, bool> known)
    {
        if (dir == null || roots.Contains(dir.FullName, StringComparer.OrdinalIgnoreCase)) return false;
        bool result;
        if (known.TryGetValue(dir.FullName, out result)) return result;
        result = GameDirs.Contains(dir.Name);
        try { result = result || Directory.EnumerateFiles(dir.FullName, "*.dll").Any(); }
        catch (Exception) { }
        result = result || BelongsToProgram(dir.Parent, roots, known);
        known[dir.FullName] = result;
        return result;
    }

    // Gruppen inhaltsgleicher Dateien; die älteste steht jeweils vorn.
    public static List<List<FileInfo>> FindDuplicates(IEnumerable<string> roots, long minBytes, CancellationToken token, IProgress<string> progress)
    {
        var bySize = Walk(roots, token, true).Where(f => f.Length >= minBytes).GroupBy(f => f.Length).Where(g => g.Count() > 1).ToList();
        var result = new List<List<FileInfo>>();
        int done = 0;
        foreach (var size in bySize)
        {
            if (progress != null) progress.Report("Vergleiche Dateien … " + (100 * done++ / bySize.Count) + " %");
            foreach (var head in GroupByHash(size, 65536, token))
                foreach (var full in GroupByHash(head, long.MaxValue, token))
                    result.Add(full.OrderBy(f => f.CreationTimeUtc).ToList());
        }
        return result.OrderByDescending(g => g[0].Length * (g.Count - 1)).ToList();
    }

    static IEnumerable<List<FileInfo>> GroupByHash(IEnumerable<FileInfo> files, long limit, CancellationToken token)
    {
        return files.Select(f => new { File = f, Hash = Hash(f, limit, token) }).Where(x => x.Hash != null)
            .GroupBy(x => x.Hash).Where(g => g.Count() > 1).Select(g => g.Select(x => x.File).ToList()).ToList();
    }

    static string Hash(FileInfo f, long limit, CancellationToken token)
    {
        try
        {
            using (var sha = SHA256.Create())
            using (var s = new FileStream(f.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20, FileOptions.SequentialScan))
            {
                var buffer = new byte[(int)Math.Min(limit, 1 << 20)];
                long total = 0; int n;
                while (total < limit && (n = s.Read(buffer, 0, (int)Math.Min(buffer.Length, limit - total))) > 0)
                {
                    token.ThrowIfCancellationRequested();
                    sha.TransformBlock(buffer, 0, n, null, 0);
                    total += n;
                }
                sha.TransformFinalBlock(buffer, 0, 0);
                return BitConverter.ToString(sha.Hash);
            }
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    public static string Size(long b)
    {
        if (b >= 1L << 30) return (b / (double)(1L << 30)).ToString("0.00") + " GB";
        if (b >= 1L << 20) return (b / (double)(1L << 20)).ToString("0.0") + " MB";
        return (b / 1024.0).ToString("0") + " KB";
    }
}

public static class Shell
{
    [StructLayout(LayoutKind.Sequential)]
    struct RecycleInfo { public int Size; public long Bytes; public long Items; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct FileOp
    {
        public IntPtr Hwnd; public uint Func; public string From; public string To; public ushort Flags;
        [MarshalAs(UnmanagedType.Bool)] public bool Aborted;
        public IntPtr Mappings; public string Title;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHQueryRecycleBin(string root, ref RecycleInfo info);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHEmptyRecycleBin(IntPtr hwnd, string root, uint flags);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHFileOperation(ref FileOp op);
    [DllImport("shell32.dll")]
    static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags, IntPtr token, out IntPtr path);

    public static ScanResult QueryBin()
    {
        var i = new RecycleInfo();
        i.Size = Marshal.SizeOf(typeof(RecycleInfo));
        var r = new ScanResult();
        if (SHQueryRecycleBin(null, ref i) != 0) return r;
        r.Count = i.Items;
        // Windows zählt auch Platz mit, den Sparse-Dateien (z. B. abgebrochene Downloads) nur vortäuschen. Deshalb selbst messen.
        var scan = new TreeScan();
        Core.ScanTree(scan, "", BinItem.Bins(), CancellationToken.None);
        r.Bytes = scan.Root.Bytes;
        return r;
    }

    public static bool EmptyBin() { return SHEmptyRecycleBin(IntPtr.Zero, null, 7) == 0; }

    // ALLOWUNDO | NOCONFIRMATION | WANTNUKEWARNING: Windows warnt, falls eine Datei nicht in den Papierkorb passt.
    public static void ToRecycleBin(IntPtr owner, IEnumerable<string> paths)
    {
        var op = new FileOp();
        op.Hwnd = owner;
        op.Func = 3;
        op.From = string.Join("\0", paths) + "\0\0";
        op.Flags = 0x40 | 0x10 | 0x4000;
        SHFileOperation(ref op);
    }

    public static string[] PersonalFolders()
    {
        return new[] { Downloads() }.Concat(new[] { Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.MyDocuments,
            Environment.SpecialFolder.MyVideos, Environment.SpecialFolder.MyPictures, Environment.SpecialFolder.MyMusic }.Select(Environment.GetFolderPath)).ToArray();
    }

    public static string Downloads()
    {
        IntPtr p;
        if (SHGetKnownFolderPath(new Guid("374DE290-123F-4565-9164-39C4925E467B"), 0, IntPtr.Zero, out p) != 0) return null;
        string s = Marshal.PtrToStringUni(p);
        Marshal.FreeCoTaskMem(p);
        return s;
    }
}

public class Category
{
    public string Name, Deletes, Keeps, Process;   // Process: muss geschlossen sein
    public string[] Roots = new string[0];
    public int MinAgeDays;
    public bool Bin, NeedsAdmin, Preselected = true;
    public ScanResult Scan;

    public bool Blocked { get { return Process != null && System.Diagnostics.Process.GetProcessesByName(Process).Length > 0; } }

    static string[] Profiles(string baseDir, params string[] subs)
    {
        if (!Directory.Exists(baseDir)) return new string[0];
        return Directory.GetDirectories(baseDir).SelectMany(p => subs.Select(s => Path.Combine(p, s))).ToArray();
    }

    static string[] In(string baseDir, params string[] subs) { return subs.Select(s => Path.Combine(baseDir, s)).ToArray(); }

    public static List<Category> All()
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string[] chromium = { "Cache", "Code Cache", "GPUCache" };
        const string webJunk = "Kopien von Bildern und Webseiten, die der Browser zum schnelleren Laden anlegt. Er lädt sie beim nächsten Besuch neu.";
        const string webKeep = "Passwörter, Lesezeichen, Verlauf, Logins und Downloads.";
        return new List<Category> {
            new Category { Name = "Temporäre Dateien", Roots = In(local, "Temp"), MinAgeDays = 7,
                Deletes = "Reste von Installationen und Programmen im Temp-Ordner, die seit über 7 Tagen nicht geändert wurden.",
                Keeps = "Deine Programme, Dokumente, Bilder und Downloads sowie alles, was neuer ist oder gerade benutzt wird." },
            new Category { Name = "Absturzberichte", Roots = In(local, "CrashDumps", @"Microsoft\Windows\WER"), MinAgeDays = 7,
                Deletes = "Fehlerprotokolle, die beim Absturz eines Programms entstanden und über 7 Tage alt sind.",
                Keeps = "Die Programme selbst und alles, was du darin gespeichert hast." },
            new Category { Name = "Chrome-Zwischenspeicher", Process = "chrome", Roots = Profiles(Path.Combine(local, @"Google\Chrome\User Data"), chromium), Deletes = webJunk, Keeps = webKeep },
            new Category { Name = "Edge-Zwischenspeicher", Process = "msedge", Roots = Profiles(Path.Combine(local, @"Microsoft\Edge\User Data"), chromium), Deletes = webJunk, Keeps = webKeep },
            new Category { Name = "Firefox-Zwischenspeicher", Process = "firefox", Roots = Profiles(Path.Combine(local, @"Mozilla\Firefox\Profiles"), "cache2"), Deletes = webJunk, Keeps = webKeep },
            new Category { Name = "Discord-Zwischenspeicher", Process = "Discord", Roots = In(Path.Combine(roaming, "discord"), chromium),
                Deletes = "Kopien von Bildern und Videos aus Chats. Discord lädt sie beim Ansehen neu.",
                Keeps = "Deine Nachrichten, Server, Freunde, Einstellungen und dein Login." },
            new Category { Name = "Grafik-Zwischenspeicher", Roots = In(local, "D3DSCache", @"NVIDIA\DXCache", @"NVIDIA\GLCache", @"AMD\DxCache"), MinAgeDays = 7, Preselected = false,
                Deletes = "Von der Grafikkarte vorberechnete Daten, über 7 Tage alt. Spiele erstellen sie neu und laden beim ersten Start etwas länger.",
                Keeps = "Deine Spiele, Spielstände und Grafikeinstellungen." },
            new Category { Name = "npm-Zwischenspeicher", Process = "node", Roots = In(local, @"npm-cache\_cacache"), Preselected = false,
                Deletes = "Heruntergeladene Pakete für die Programmierung mit Node.js. npm lädt sie bei Bedarf neu.",
                Keeps = "Deine Projekte und alles, was darin installiert ist." },
            new Category { Name = "pip-Zwischenspeicher", Process = "python", Roots = In(local, @"pip\cache"), Preselected = false,
                Deletes = "Heruntergeladene Pakete für die Programmierung mit Python. pip lädt sie bei Bedarf neu.",
                Keeps = "Deine Projekte und alle installierten Pakete." },
            new Category { Name = "Temporäre Windows-Dateien", Roots = In(win, "Temp"), MinAgeDays = 7, NeedsAdmin = true,
                Deletes = "Reste von Windows und Installationen im Windows-Temp-Ordner, über 7 Tage alt.",
                Keeps = "Windows selbst, deine Programme und alle persönlichen Dateien." },
            new Category { Name = "Alte Windows-Update-Downloads", Roots = In(win, @"SoftwareDistribution\Download"), MinAgeDays = 14, NeedsAdmin = true,
                Deletes = "Heruntergeladene Update-Dateien, über 14 Tage alt. Braucht Windows eine davon noch, lädt es sie neu.",
                Keeps = "Alle bereits installierten Updates." },
            new Category { Name = "Papierkorb", Bin = true, Preselected = false,
                Deletes = "Alles, was im Papierkorb liegt, auf allen Laufwerken. Das können auch persönliche Dateien sein.",
                Keeps = "Alles außerhalb des Papierkorbs. Schau vorher über „Ansehen“ hinein." }
        }.Where(c => c.Bin || c.Roots.Any(Directory.Exists)).ToList();
    }
}

// Schaltet Autostart-Einträge wie der Task-Manager um: Der Eintrag selbst bleibt erhalten.
public class StartupEntry
{
    const string Cv = @"Software\Microsoft\Windows\CurrentVersion\";
    public string Name, Command, ApprovedPath;
    public bool Machine, Enabled;

    public static List<StartupEntry> All()
    {
        var list = new List<StartupEntry>();
        FromRegistry(list, false, Cv + "Run", "Run");
        FromRegistry(list, true, Cv + "Run", "Run");
        FromRegistry(list, true, @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run", "Run32");
        FromFolder(list, false, Environment.SpecialFolder.Startup);
        FromFolder(list, true, Environment.SpecialFolder.CommonStartup);
        return list.OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    static RegistryKey Hive(bool machine) { return machine ? Registry.LocalMachine : Registry.CurrentUser; }

    static void Add(List<StartupEntry> list, bool machine, string name, string command, string approved)
    {
        string path = Cv + @"Explorer\StartupApproved\" + approved;
        list.Add(new StartupEntry { Name = name, Command = command, Machine = machine, ApprovedPath = path, Enabled = IsEnabled(Hive(machine), path, name) });
    }

    static void FromRegistry(List<StartupEntry> list, bool machine, string path, string approved)
    {
        using (RegistryKey k = Hive(machine).OpenSubKey(path))
            if (k != null)
                foreach (string n in k.GetValueNames().Where(n => n != ""))
                    Add(list, machine, n, Convert.ToString(k.GetValue(n)), approved);
    }

    static void FromFolder(List<StartupEntry> list, bool machine, Environment.SpecialFolder folder)
    {
        string dir = Environment.GetFolderPath(folder);
        if (dir == "" || !Directory.Exists(dir)) return;
        foreach (string f in Directory.GetFiles(dir))
            if (!Path.GetFileName(f).Equals("desktop.ini", StringComparison.OrdinalIgnoreCase))
                Add(list, machine, Path.GetFileName(f), f, "StartupFolder");
    }

    public static bool IsEnabled(RegistryKey hive, string path, string name)
    {
        using (RegistryKey k = hive.OpenSubKey(path))
        {
            var v = k == null ? null : k.GetValue(name) as byte[];
            return v == null || v.Length == 0 || (v[0] & 1) == 0;
        }
    }

    public static void SetEnabled(RegistryKey hive, string path, string name, bool on)
    {
        var v = new byte[12];
        v[0] = (byte)(on ? 2 : 3);
        if (!on) BitConverter.GetBytes(DateTime.UtcNow.ToFileTimeUtc()).CopyTo(v, 4);
        using (RegistryKey k = hive.CreateSubKey(path)) k.SetValue(name, v, RegistryValueKind.Binary);
    }

    public void Set(bool on) { SetEnabled(Hive(Machine), ApprovedPath, Name, on); Enabled = on; }
}

public static class Machine
{
    [StructLayout(LayoutKind.Sequential)]
    struct MemoryStatus
    {
        public uint Length, Load; public ulong Total, Free, PageTotal, PageFree, VirtualTotal, VirtualFree, Extended;
    }
    [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MemoryStatus m);
    [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
    static long lastIdle, lastTotal;

    public static bool IsAdmin
    {
        get { return new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator); }
    }

    public static void Memory(out long used, out long total)
    {
        var m = new MemoryStatus();
        m.Length = (uint)Marshal.SizeOf(typeof(MemoryStatus));
        GlobalMemoryStatusEx(ref m);
        total = (long)m.Total; used = (long)(m.Total - m.Free);
    }

    // Auslastung seit dem letzten Aufruf. Die Kernel-Zeit enthält die Leerlaufzeit.
    public static double Cpu()
    {
        long idle, kernel, user;
        GetSystemTimes(out idle, out kernel, out user);
        long total = kernel + user, dt = total - lastTotal, di = idle - lastIdle;
        bool first = lastTotal == 0;
        lastTotal = total; lastIdle = idle;
        return first || dt <= 0 ? 0 : 100.0 * (dt - di) / dt;
    }
}
