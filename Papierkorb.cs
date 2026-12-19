// Die Seite „Papierkorb“: gelöschte Dateien ansehen und an ihren alten Ort zurücklegen.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

// Windows legt je gelöschtem Eintrag zwei Dateien ab: $R… ist der Inhalt, $I… merkt sich Ort und Zeitpunkt.
public class BinItem
{
    public string Info, Content, Origin;
    public DateTime Deleted;
    public bool IsFolder;
    public long Bytes;

    [DllImport("shell32.dll")] static extern int SHUpdateRecycleBinIcon();

    public static string[] Bins()
    {
        string user = WindowsIdentity.GetCurrent().User.Value;
        return DriveInfo.GetDrives().Where(d => d.IsReady).Select(d => Path.Combine(d.Name, "$Recycle.Bin", user)).Where(Directory.Exists).ToArray();
    }

    public static List<BinItem> All(CancellationToken token)
    {
        var list = new List<BinItem>();
        foreach (string bin in Bins())
            foreach (string info in Directory.GetFiles(bin, "$I*"))
            {
                token.ThrowIfCancellationRequested();
                BinItem item = Read(info);
                if (item != null) list.Add(item);
            }
        return list;
    }

    // Aufbau: 8 Byte Fassung, 8 Byte Größe, 8 Byte Löschzeit, dann der alte Pfad (ab Fassung 2 mit Länge davor).
    public static BinItem Read(string info)
    {
        try
        {
            var item = new BinItem { Info = info, Content = Path.Combine(Path.GetDirectoryName(info), "$R" + Path.GetFileName(info).Substring(2)) };
            item.IsFolder = Directory.Exists(item.Content);
            if (!item.IsFolder && !File.Exists(item.Content)) return null;
            byte[] b = File.ReadAllBytes(info);
            long version = BitConverter.ToInt64(b, 0);
            item.Deleted = DateTime.FromFileTimeUtc(BitConverter.ToInt64(b, 16)).ToLocalTime();
            int start = version >= 2 ? 28 : 24;
            item.Origin = Encoding.Unicode.GetString(b, start, b.Length - start).Split('\0')[0];
            // Der Papierkorb gehört immer zu demselben Laufwerk wie der alte Ort.
            if (!string.Equals(Path.GetPathRoot(item.Origin), Path.GetPathRoot(info), StringComparison.OrdinalIgnoreCase)) return null;
            if (item.IsFolder)
            {
                var scan = new TreeScan();
                Core.ScanTree(scan, "", new[] { item.Content }, CancellationToken.None);
                item.Bytes = scan.Root.Bytes;
            }
            else item.Bytes = Core.SizeOnDisk(new FileInfo(item.Content));
            return item;
        }
        catch (Exception) { return null; }   // beschädigt, kein Zugriff oder gerade verschwunden
    }

    // Überschreibt nie etwas: Ist der alte Platz belegt, bekommt die Datei einen Zusatz im Namen.
    public string Restore()
    {
        string folder = Path.GetDirectoryName(Origin), target = Origin;
        Directory.CreateDirectory(folder);
        string name = IsFolder ? Path.GetFileName(Origin) : Path.GetFileNameWithoutExtension(Origin), extension = IsFolder ? "" : Path.GetExtension(Origin);
        for (int i = 1; File.Exists(target) || Directory.Exists(target); i++)
            target = Path.Combine(folder, name + " (wiederhergestellt" + (i > 1 ? " " + i : "") + ")" + extension);
        if (IsFolder) Directory.Move(Content, target); else File.Move(Content, target);
        try { File.Delete(Info); }
        catch (Exception) { }   // nur der Merkzettel, der Inhalt ist schon zurück
        return target;
    }

    public static void RefreshIcon() { SHUpdateRecycleBinIcon(); }
}

public partial class App
{
    async Task ScanBinPage()
    {
        List<BinItem> items = await Cancellable("Lese den Papierkorb …", t => BinItem.All(t));
        bin.Rows = items.Select(i => new Row { Title = Path.GetFileName(i.Origin), IsFolder = i.IsFolder, Path = i.Content, Bytes = i.Bytes, Right = Core.Size(i.Bytes), Date = i.Deleted, Tag = i, Changed = OnPick,
            Sub = (i.IsFolder ? "Ordner  ·  " : "") + "gelöscht " + i.Deleted.ToString("dd.MM.yyyy HH:mm") + "  ·  war in " + Path.GetDirectoryName(i.Origin) }).ToList();
        bin.Scanned = true;
        bin.Empty = "Der Papierkorb ist leer.";
        bin.Status = bin.Rows.Count.ToString("N0") + " Einträge, zusammen " + Core.Size(bin.Rows.Sum(r => r.Bytes)) + ". Endgültig leeren kannst du ihn auf der Seite „Datenmüll“.";
    }

    async Task RestoreChosen()
    {
        var chosen = bin.Rows.Where(r => r.Checked).Select(r => (BinItem)r.Tag).ToList();
        Busy("Stelle wieder her …");
        int done = 0, renamed = 0;
        string problem = null, last = null;
        await Task.Run(() =>
        {
            foreach (BinItem i in chosen)
                try
                {
                    last = i.Restore();
                    done++;
                    if (last != i.Origin) renamed++;
                }
                catch (UnauthorizedAccessException) { problem = admin ? "Windows verweigert den Zugriff." : "Dafür fehlen Administratorrechte."; }
                catch (Exception ex) { problem = ex.Message; }
            BinItem.RefreshIcon();
        });
        await ScanBinPage();
        bin.Status = (done == 1 ? "Wiederhergestellt: " + last : done + " von " + chosen.Count + " Einträgen liegen wieder an ihrem alten Ort.") +
            (renamed > 0 ? " Am alten Ort lag schon etwas mit gleichem Namen, deshalb steht bei " + renamed + " jetzt „(wiederhergestellt)“ im Namen." : "") +
            (problem != null ? " Nicht alles hat geklappt: " + problem : "");
    }
}
