// Selbst-Update: vergleicht die eigene Version mit version.txt im Netz und tauscht die EXE aus.
using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Controls;

[assembly: AssemblyTitle("PC-Aufräumer")]
[assembly: AssemblyVersion(Updater.Current)]
[assembly: AssemblyFileVersion(Updater.Current)]

public class UpdateInfo { public Version Version; public string Sha256; }

public static class Updater
{
    public const string Current = "1.8.0.0";

    // Ordner im Netz mit version.txt und PC-Aufraeumer.exe, mit / am Ende.
    // version.txt: 1. Zeile Version (z. B. 1.4.0.0), 2. Zeile SHA-256 der EXE.
    public static readonly string Source = "https://github.com/EnergyPlayYT/pc-aufraeumer/releases/latest/download/";

    static byte[] Download(string url, int maxBytes)
    {
        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        var request = (HttpWebRequest)WebRequest.Create(url);
        request.Timeout = request.ReadWriteTimeout = 20000;
        request.UserAgent = "PC-Aufraeumer";
        request.CachePolicy = new System.Net.Cache.RequestCachePolicy(System.Net.Cache.RequestCacheLevel.NoCacheNoStore);
        using (WebResponse response = request.GetResponse())
        {
            // Nur verschlüsselt, auch nach Weiterleitungen. Ausnahme: ein Testserver auf diesem PC.
            if (response.ResponseUri.Scheme != "https" && !response.ResponseUri.IsLoopback) throw new InvalidDataException("Die Verbindung ist nicht verschlüsselt.");
            using (Stream s = response.GetResponseStream())
            using (var m = new MemoryStream())
            {
                var buffer = new byte[81920];
                int n;
                while ((n = s.Read(buffer, 0, buffer.Length)) > 0)
                {
                    m.Write(buffer, 0, n);
                    if (m.Length > maxBytes) throw new InvalidDataException("Der Download ist unerwartet groß.");
                }
                return m.ToArray();
            }
        }
    }

    // null = schon aktuell
    public static UpdateInfo Check(string source, string current)
    {
        string[] lines = Encoding.UTF8.GetString(Download(source + "version.txt", 4096)).Trim('\uFEFF').Split('\n');
        Version v;
        if (lines.Length < 2 || !Version.TryParse(lines[0].Trim(), out v)) throw new InvalidDataException("Die Update-Information ist unlesbar.");
        return v > new Version(current) ? new UpdateInfo { Version = v, Sha256 = lines[1].Trim() } : null;
    }

    // Eine laufende EXE lässt sich nicht überschreiben, aber umbenennen. Geht etwas schief, bleibt die alte Version.
    public static void Install(string source, UpdateInfo info, string exe)
    {
        byte[] data = Download(source + "PC-Aufraeumer.exe", 50 << 20);
        using (var sha = SHA256.Create())
            if (!BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "").Equals(info.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Die Prüfsumme stimmt nicht, das Update wurde verworfen.");

        string fresh = exe + ".neu", old = exe + ".alt";
        try
        {
            File.WriteAllBytes(fresh, data);
            if (AssemblyName.GetAssemblyName(fresh).Version != info.Version) throw new InvalidDataException("Die geladene Version passt nicht zur Ankündigung.");
            File.Delete(old);
            File.Move(exe, old);
            try { File.Move(fresh, exe); }
            catch (Exception) { File.Move(old, exe); throw; }
        }
        finally { try { File.Delete(fresh); } catch (Exception) { } }
    }

    // Nach dem Neustart: Die Vorgängerversion braucht einen Moment, bis sie beendet ist.
    public static async Task RemoveOld(string exe)
    {
        for (int i = 0; i < 20 && File.Exists(exe + ".alt"); i++)
        {
            try { File.Delete(exe + ".alt"); }
            catch (Exception) { }
            await Task.Delay(500);
        }
    }
}

public partial class App
{
    UpdateInfo update;

    static string Exe { get { return Assembly.GetExecutingAssembly().Location; } }
    static string Short(Version v) { return v.ToString(3); }

    async void SetUpUpdates()
    {
        string version = "Version " + Short(new Version(Updater.Current));
        Text("UpdateText", version);
        Show(Btn("UpdateBtn"), Updater.Source != "");
        Btn("UpdateBtn").Click += async (s, e) => { if (update == null) await LookForUpdate(version, true); else await InstallUpdate(); };
        await Updater.RemoveOld(Exe);
        if (Updater.Source != "") await LookForUpdate(version, false);
    }

    // Beim Start still im Hintergrund, damit fehlendes Internet niemanden stört.
    async Task LookForUpdate(string version, bool loud)
    {
        Btn("UpdateBtn").IsEnabled = false;
        if (loud) Text("UpdateText", "Suche nach Updates …");
        try
        {
            update = await Task.Run(() => Updater.Check(Updater.Source, Updater.Current));
            Text("UpdateText", update != null ? "Version " + Short(update.Version) + " ist da." : loud ? version + " ist aktuell." : version);
            if (update != null)
            {
                Btn("UpdateBtn").Content = "Jetzt aktualisieren";
                Btn("UpdateBtn").Style = (System.Windows.Style)win.FindResource("Primary");
            }
        }
        catch (Exception) { Text("UpdateText", loud ? "Update-Suche fehlgeschlagen. Bist du online?" : version); }
        Btn("UpdateBtn").IsEnabled = true;
    }

    async Task InstallUpdate()
    {
        if (busy != null) { Text("UpdateText", "Warte, bis der laufende Vorgang fertig ist."); return; }
        Busy("Aktualisiere den PC-Aufräumer …");
        Btn("UpdateBtn").IsEnabled = false;
        Text("UpdateText", "Lade Version " + Short(update.Version) + " …");
        string problem = null;
        try { await Task.Run(() => Updater.Install(Updater.Source, update, Exe)); }
        catch (UnauthorizedAccessException) { problem = "In diesem Ordner darf ich nichts ändern. Verschiebe die App z. B. auf den Desktop."; }
        catch (Exception ex) { problem = "Update fehlgeschlagen: " + ex.Message; }
        busy = null;
        if (problem == null)
        {
            Process.Start(new ProcessStartInfo(Exe) { UseShellExecute = false });
            win.Close();
            return;
        }
        Text("UpdateText", problem);
        Btn("UpdateBtn").IsEnabled = true;
        RenderFooter();
    }
}
