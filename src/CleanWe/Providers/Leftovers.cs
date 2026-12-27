using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using CleanWe.Core;
using Microsoft.Win32;

namespace CleanWe.Providers;

public sealed class Leftover
{
    public string Kind { get; set; }   // folder, regkey, runvalue, service, task, firewall, apppath
    public string Path { get; set; }
    public string Name { get; set; }   // vrijednost (Run), naziv servisa/zadatka/pravila
    public string Detail { get; set; }
    public long Size { get; set; }
}

/// <summary>
/// Dubinsko traženje ostataka nakon deinstalacije (kao Revo Uninstaller): mape u Program Files, ProgramData i AppData,
/// ključevi u registru, servisi, zakazani zadaci, unosi u pokretanju, pravila vatrozida i App Paths.
/// Mape idu u Koš za smeće, a ključevi registra se prije brisanja izvoze, pa se mogu vratiti poništavanjem sesije.
/// </summary>
public static class Leftovers
{
    private static readonly HashSet<string> Generic = new(StringComparer.OrdinalIgnoreCase)
    {
        "microsoft", "windows", "intel", "nvidia", "amd", "google", "apple", "common files", "programs", "program files", "temp", "tmp", "packages",
        "classes", "policies", "wow6432node", "clients", "registeredapplications", "system", "software", "setup", "installer", "update", "updater",
        "app", "apps", "application", "data", "cache", "logs", "config", "settings", "users", "public", "default", "mozilla", "java", "oracle",
        "realtek", "dell", "hp", "lenovo", "asus", "acer", "office", "games", "tools", "utilities", "driver", "drivers", "common", "shared", "inc", "corp"
    };

    public static string CleanName(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "";
        s = Regex.Replace(s, @"\(.*?\)|\[.*?\]", " ");
        s = Regex.Replace(s, @"\b(x64|x86|64-bit|32-bit|64 bit|32 bit|amd64|win64|win32)\b", " ", RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"\s+v?\d+(\.\d+)+.*$", "");
        s = Regex.Replace(s, @"\s+-\s+.*$", "");
        return Regex.Replace(s, @"\s+", " ").Trim(' ', '-', '_', '.');
    }

    public static string CleanPublisher(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "";
        s = Regex.Replace(s, @"[,.]", " ");
        s = Regex.Replace(s, @"\b(corporation|corp|incorporated|inc|ltd|limited|llc|gmbh|co|company|s ?a|ag|bv|srl|software|technologies|technology|international)\b", " ", RegexOptions.IgnoreCase);
        return Regex.Replace(s, @"\s+", " ").Trim();
    }

    private static string Norm(string s) => Regex.Replace((s ?? "").ToLowerInvariant(), @"[^a-z0-9]", "");

    private static bool Matches(string name, IEnumerable<string> terms)
    {
        var n = Norm(name);
        if (n.Length < 3) return false;
        foreach (var t in terms)
        {
            var nt = Norm(t);
            if (nt.Length < 3) continue;
            if (n == nt) return true;
            // Samo ime koje je jednako ili duže od imena programa (npr. „WPS Office 12” za „WPS Office”), nikad kraće.
            if (nt.Length >= 6 && n.StartsWith(nt)) return true;
        }
        return false;
    }

    public static async Task<List<Leftover>> FindAsync(UninstallProvider.Entry e, IReadOnlyList<UninstallProvider.Entry> others)
    {
        var product = CleanName(e.Name);
        var dirName = string.IsNullOrEmpty(e.InstallLocation) ? null : System.IO.Path.GetFileName(e.InstallLocation.TrimEnd('\\'));
        var publisher = CleanPublisher(e.Publisher);
        var terms = new[] { product, dirName, e.Family?.Split('_')[0] }.Where(t => !string.IsNullOrWhiteSpace(t) && !Generic.Contains(t) && Norm(t).Length >= 3).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        // „Drugi” programi: ne isti zapis i ne isti program upisan na drugom mjestu.
        others = others.Where(o => o != e && !string.Equals(o.Name, e.Name, StringComparison.OrdinalIgnoreCase)).ToList();

        // Izdavač se smije brisati samo ako nijedan drugi instalirani program nema istog izdavača.
        var pubUnique = publisher.Length >= 3 && !Generic.Contains(publisher)
                        && !others.Any(o => Norm(CleanPublisher(o.Publisher)) == Norm(publisher));
        var pubTerms = new List<string>();
        if (pubUnique) pubTerms.Add(publisher);
        // Pojedine riječi izdavača (npr. „Kingsoft” iz „Zhuhai Kingsoft Office”), ako ih nema nijedan drugi program
        foreach (var word in publisher.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => w.Length >= 5 && !Generic.Contains(w)))
            if (!others.Any(o => (o.Publisher ?? "").Contains(word, StringComparison.OrdinalIgnoreCase) || (o.Name ?? "").Contains(word, StringComparison.OrdinalIgnoreCase)))
                pubTerms.Add(word);
        if (!string.IsNullOrEmpty(e.InstallLocation))
        {
            var parent = System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(e.InstallLocation.TrimEnd('\\')) ?? "");
            if (!string.IsNullOrEmpty(parent) && !Generic.Contains(parent) && !IsRootFolderName(parent)
                && !others.Any(o => (o.InstallLocation ?? "").Contains("\\" + parent + "\\", StringComparison.OrdinalIgnoreCase)))
                pubTerms.Add(parent);
        }

        // Mape koje pripadaju drugim programima nikad se ne diraju.
        var otherDirs = others.Where(o => !string.IsNullOrEmpty(o.InstallLocation)).Select(o => o.InstallLocation.TrimEnd('\\')).ToList();
        var otherNames = others.Select(o => Norm(CleanName(o.Name))).Where(n => n.Length >= 3).ToHashSet();
        bool OwnedByOther(string path)
        {
            var p = path.TrimEnd('\\');
            if (otherDirs.Any(d => d.StartsWith(p + "\\", StringComparison.OrdinalIgnoreCase) || d.Equals(p, StringComparison.OrdinalIgnoreCase))) return true;
            var leaf = Norm(System.IO.Path.GetFileName(p));
            return otherNames.Contains(leaf) && !terms.Any(t => Norm(t) == leaf);
        }

        var found = new List<Leftover>();
        void AddFolder(string path, string why)
        {
            if (!Directory.Exists(path) || found.Any(f => f.Kind == "folder" && path.StartsWith(f.Path + "\\", StringComparison.OrdinalIgnoreCase) || f.Path.Equals(path, StringComparison.OrdinalIgnoreCase))) return;
            if (!IsSafeFolder(path) || OwnedByOther(path)) return;
            found.RemoveAll(f => f.Kind == "folder" && f.Path.StartsWith(path + "\\", StringComparison.OrdinalIgnoreCase));
            found.Add(new Leftover { Kind = "folder", Path = path, Detail = why, Size = FolderSize(path) });
        }

        await Task.Run(() =>
        {
            // ── Mape ──
            if (!string.IsNullOrEmpty(e.InstallLocation)) AddFolder(e.InstallLocation, "mapa programa");
            var roots = new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFilesX86),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"),
                System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AppData", "LocalLow"),
                System.IO.Path.GetTempPath()
            }.Where(r => !string.IsNullOrEmpty(r) && Directory.Exists(r)).Distinct(StringComparer.OrdinalIgnoreCase);
            foreach (var root in roots)
            {
                IEnumerable<string> dirs;
                try { dirs = Directory.GetDirectories(root); } catch { continue; }
                foreach (var d in dirs)
                {
                    var leaf = System.IO.Path.GetFileName(d);
                    if (Matches(leaf, terms)) { AddFolder(d, "podaci programa"); continue; }
                    if (Matches(leaf, pubTerms))
                    {
                        // Mapa izdavača: obriši proizvode unutra, a cijelu mapu samo ako ne sadrži ništa drugo.
                        string[] subs;
                        try { subs = Directory.GetDirectories(d); } catch { continue; }
                        var mine = subs.Where(s => Matches(System.IO.Path.GetFileName(s), terms)).ToList();
                        if (subs.All(s => mine.Contains(s) || !OwnedByOther(s))) AddFolder(d, "mapa izdavača");
                        else foreach (var s in mine) AddFolder(s, "podaci programa");
                    }
                }
            }

            // ── Registar ──
            void ScanReg(RegistryHive hive, RegistryView view, string root)
            {
                using var b = RegistryKey.OpenBaseKey(hive, view);
                using var k = b.OpenSubKey(root);
                if (k == null) return;
                foreach (var sub in k.GetSubKeyNames())
                {
                    if (Generic.Contains(sub)) continue;
                    var path = Reg.Join(hive, root + "\\" + sub);
                    if (Matches(sub, terms)) { found.Add(new Leftover { Kind = "regkey", Path = path, Detail = "postavke programa" }); continue; }
                    if (Matches(sub, pubTerms))
                    {
                        using var pk = k.OpenSubKey(sub);
                        var subs = pk?.GetSubKeyNames() ?? Array.Empty<string>();
                        var mine = subs.Where(s => Matches(s, terms)).ToList();
                        found.Add(new Leftover { Kind = "regkey", Path = path, Detail = "postavke izdavača" });
                        else foreach (var s in mine) found.Add(new Leftover { Kind = "regkey", Path = path + "\\" + s, Detail = "postavke programa" });
                    }
                }
            }
            ScanReg(RegistryHive.CurrentUser, RegistryView.Registry64, "Software");
            ScanReg(RegistryHive.CurrentUser, RegistryView.Registry64, @"Software\WOW6432Node");
            ScanReg(RegistryHive.LocalMachine, RegistryView.Registry64, "SOFTWARE");
            ScanReg(RegistryHive.LocalMachine, RegistryView.Registry32, "SOFTWARE");

            var dir = e.InstallLocation?.TrimEnd('\\');
            bool PointsIntoDir(string cmd) => !string.IsNullOrEmpty(dir) && dir.Length > 6 && !string.IsNullOrEmpty(cmd)
                                              && Environment.ExpandEnvironmentVariables(cmd).Contains(dir + "\\", StringComparison.OrdinalIgnoreCase);

            // App Paths
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                using var b = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
                using var ap = b.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths");
                if (ap == null) continue;
                foreach (var s in ap.GetSubKeyNames())
                {
                    using var sk = ap.OpenSubKey(s);
                    if (PointsIntoDir(sk?.GetValue("") as string))
                        found.Add(new Leftover { Kind = "regkey", Path = Reg.Join(RegistryHive.LocalMachine, (view == RegistryView.Registry32 ? @"SOFTWARE\WOW6432Node" : "SOFTWARE") + @"\Microsoft\Windows\CurrentVersion\App Paths\" + s), Detail = "App Paths" });
                }
            }

            // Pokretanje (Run)
            foreach (var (hive, view) in new[] { (RegistryHive.CurrentUser, RegistryView.Registry64), (RegistryHive.LocalMachine, RegistryView.Registry64), (RegistryHive.LocalMachine, RegistryView.Registry32) })
            {
                using var b = RegistryKey.OpenBaseKey(hive, view);
                using var rk = b.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Run");
                if (rk == null) continue;
                foreach (var n in rk.GetValueNames())
                    if (PointsIntoDir(rk.GetValue(n) as string) || Matches(n, terms))
                        found.Add(new Leftover { Kind = "runvalue", Path = Reg.Join(hive, (view == RegistryView.Registry32 && hive == RegistryHive.LocalMachine ? @"SOFTWARE\WOW6432Node" : "SOFTWARE") + @"\Microsoft\Windows\CurrentVersion\Run"), Name = n, Detail = "pokretanje s Windowsom" });
            }

            // Servisi
            using (var sv = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services"))
                if (sv != null)
                    foreach (var s in sv.GetSubKeyNames())
                    {
                        using var sk = sv.OpenSubKey(s);
                        if (PointsIntoDir(sk?.GetValue("ImagePath") as string))
                            found.Add(new Leftover { Kind = "service", Path = $@"HKLM\SYSTEM\CurrentControlSet\Services\{s}", Name = s, Detail = "servis" });
                    }
        });

        // Zakazani zadaci i pravila vatrozida koji pokazuju u mapu programa
        if (!string.IsNullOrEmpty(e.InstallLocation) && e.InstallLocation.Length > 6)
        {
            var d = Proc.Quote(e.InstallLocation.TrimEnd('\\') + "\\");
            var ps = $"$d={d}; Get-ScheduledTask -ErrorAction SilentlyContinue | Where-Object {{ $_.TaskPath -notlike '\\Microsoft\\*' -and (@($_.Actions | Where-Object {{ $_.Execute -and [Environment]::ExpandEnvironmentVariables($_.Execute.Trim('\"')).StartsWith($d, 'OrdinalIgnoreCase') }}).Count -gt 0) }} | ForEach-Object {{ 'TASK|' + $_.TaskPath + '|' + $_.TaskName }}; " +
                     "Get-NetFirewallApplicationFilter -ErrorAction SilentlyContinue | Where-Object { $_.Program -and [Environment]::ExpandEnvironmentVariables($_.Program).StartsWith($d, 'OrdinalIgnoreCase') } | Get-NetFirewallRule -ErrorAction SilentlyContinue | ForEach-Object { 'FW|' + $_.Name + '|' + $_.DisplayName }";
            var r = await Proc.PowerShellAsync(ps, 180);
            foreach (var l in r.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var p = l.Split('|');
                if (p[0] == "TASK" && p.Length >= 3) found.Add(new Leftover { Kind = "task", Path = p[1], Name = p[2], Detail = "zakazani zadatak" });
                if (p[0] == "FW" && p.Length >= 3) found.Add(new Leftover { Kind = "firewall", Path = p[1], Name = p[2], Detail = "pravilo vatrozida" });
            }
        }

        // Ključ ne smije biti unutar već pronađenog ključa
        return found.Where(f => f.Kind != "regkey" || !found.Any(o => o != f && o.Kind == "regkey" && f.Path.StartsWith(o.Path + "\\", StringComparison.OrdinalIgnoreCase)))
                    .GroupBy(f => f.Kind + "|" + f.Path + "|" + f.Name, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();
    }

    public static async Task DeleteAsync(List<Leftover> list, string installDir, Recorder rec)
    {
        // Programi koji još rade iz mape programa zaključavaju datoteke — zatvori ih.
        KillFrom(list.Where(l => l.Kind == "folder").Select(l => l.Path).Append(installDir).Where(x => !string.IsNullOrEmpty(x)), rec);

        var regBackup = System.IO.Path.Combine(Paths.Backups, "Registry", DateTime.Now.ToString("yyyyMMdd-HHmmss"));
        foreach (var l in list.OrderBy(l => l.Kind switch { "service" => 0, "task" => 1, "firewall" => 2, "runvalue" => 3, "regkey" => 4, _ => 5 }))
        {
            try
            {
                switch (l.Kind)
                {
                    case "service":
                    {
                        Directory.CreateDirectory(regBackup);
                        var file = System.IO.Path.Combine(regBackup, "svc-" + Paths.Safe(l.Name) + ".reg");
                        await Proc.CmdAsync($"reg export \"{RegFull(l.Path)}\" \"{file}\" /y", 60);
                        await Proc.CmdAsync($"sc stop \"{l.Name}\"", 60);
                        await Proc.CmdAsync($"sc delete \"{l.Name}\"", 60);
                        rec.UndoCommand($"reg import \"{file}\"");
                        rec.Say($"  ✓ Servis obrisan: {l.Name}");
                        break;
                    }
                    case "task":
                    {
                        var dir = System.IO.Path.Combine(Paths.Backups, "Tasks");
                        Directory.CreateDirectory(dir);
                        var xml = System.IO.Path.Combine(dir, $"{DateTime.Now:yyyyMMdd-HHmmss}-{Paths.Safe(l.Name)}.xml");
                        await Proc.PowerShellAsync($"Export-ScheduledTask -TaskPath {Proc.Quote(l.Path)} -TaskName {Proc.Quote(l.Name)} | Set-Content -Path {Proc.Quote(xml)} -Encoding Unicode; Unregister-ScheduledTask -TaskPath {Proc.Quote(l.Path)} -TaskName {Proc.Quote(l.Name)} -Confirm:$false", 60);
                        rec.UndoPowerShell($"Register-ScheduledTask -Xml (Get-Content -Raw -Path {Proc.Quote(xml)}) -TaskPath {Proc.Quote(l.Path)} -TaskName {Proc.Quote(l.Name)} -Force | Out-Null");
                        rec.Say($"  ✓ Zakazani zadatak obrisan: {l.Path}{l.Name}");
                        break;
                    }
                    case "firewall":
                        await Proc.PowerShellAsync($"Remove-NetFirewallRule -Name {Proc.Quote(l.Path)} -ErrorAction SilentlyContinue", 60);
                        rec.Say($"  ✓ Pravilo vatrozida obrisano: {l.Name}");
                        break;
                    case "runvalue":
                        rec.DeleteValue(l.Path, l.Name);
                        rec.Say($"  ✓ Uklonjeno iz pokretanja: {l.Name}");
                        break;
                    case "regkey":
                    {
                        Directory.CreateDirectory(regBackup);
                        var file = System.IO.Path.Combine(regBackup, Paths.Safe(l.Path.Replace('\\', '_')) + ".reg");
                        if (file.Length > 240) file = System.IO.Path.Combine(regBackup, Guid.NewGuid().ToString("N") + ".reg");
                        var ex = await Proc.CmdAsync($"reg export \"{RegFull(l.Path)}\" \"{file}\" /y", 60);
                        var (hive, sub) = Reg.Split(l.Path);
                        using (var root = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64)) root.DeleteSubKeyTree(sub, false);
                        if (ex.Ok) rec.UndoCommand($"reg import \"{file}\"");
                        rec.Say($"  ✓ Ključ registra obrisan: {l.Path}");
                        break;
                    }
                    case "folder":
                        if (!Directory.Exists(l.Path)) break;
                        if (RecycleDelete(l.Path) && !Directory.Exists(l.Path)) rec.Say($"  ✓ Mapa premještena u Koš za smeće: {l.Path} ({Text.Size(l.Size)})");
                        else
                        {
                            try { Directory.Delete(l.Path, true); rec.Say($"  ✓ Mapa obrisana: {l.Path}"); }
                            catch (Exception exd)
                            {
                                ScheduleDelete(l.Path);
                                rec.Say($"  ⚠ Dio mape {l.Path} je zaključan ({exd.Message}); bit će obrisan nakon ponovnog pokretanja.");
                            }
                        }
                        break;
                }
            }
            catch (Exception ex) { rec.Say($"  ⚠ {l.Path} {l.Name}: {ex.Message}"); Log.Error("Leftover " + l.Path, ex); }
        }
        if (list.Any(l => l.Kind == "folder")) rec.AddUndo(new UndoStep { Type = "Note", Note = "Obrisane mape programa nalaze se u Košu za smeće i mogu se vratiti odande." });
    }

    private static string RegFull(string path) => path.Replace("HKLM\\", "HKEY_LOCAL_MACHINE\\").Replace("HKCU\\", "HKEY_CURRENT_USER\\");

    internal static void KillFrom(IEnumerable<string> dirs, Recorder rec)
    {
        var list = dirs.Select(d => d.TrimEnd('\\') + "\\").ToList();
        foreach (var p in Process.GetProcesses())
        {
            try
            {
                var file = p.MainModule?.FileName;
                if (file != null && list.Any(d => file.StartsWith(d, StringComparison.OrdinalIgnoreCase)))
                {
                    p.Kill(true);
                    rec.Say($"  Zatvoren proces: {p.ProcessName}");
                }
            }
            catch { }
        }
    }

    private static bool IsRootFolderName(string name) =>
        name.Equals("Program Files", StringComparison.OrdinalIgnoreCase) || name.Equals("Program Files (x86)", StringComparison.OrdinalIgnoreCase)
        || name.Equals("AppData", StringComparison.OrdinalIgnoreCase) || name.Equals("Local", StringComparison.OrdinalIgnoreCase)
        || name.Equals("Roaming", StringComparison.OrdinalIgnoreCase) || name.Equals("ProgramData", StringComparison.OrdinalIgnoreCase)
        || name.Equals("Programs", StringComparison.OrdinalIgnoreCase);

    public static bool IsSafeFolder(string dir)
    {
        try
        {
            var full = System.IO.Path.GetFullPath(dir).TrimEnd('\\');
            var forbidden = new[]
            {
                System.IO.Path.GetPathRoot(full)?.TrimEnd('\\'),
                Environment.GetFolderPath(Environment.SpecialFolder.Windows), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFilesX86),
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
                System.IO.Path.GetTempPath().TrimEnd('\\'), System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"),
                System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AppData", "LocalLow")
            }.Where(x => !string.IsNullOrEmpty(x)).Select(x => x.TrimEnd('\\'));
            if (forbidden.Any(x => string.Equals(x, full, StringComparison.OrdinalIgnoreCase))) return false;
            if (full.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows) + "\\", StringComparison.OrdinalIgnoreCase)) return false;
            if (Generic.Contains(System.IO.Path.GetFileName(full))) return false;
            if (full.StartsWith(Paths.Data.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return false; // cleanWeova mapa
            var exeDir = System.IO.Path.GetDirectoryName(Paths.ExePath);
            if (exeDir != null && exeDir.StartsWith(full, StringComparison.OrdinalIgnoreCase)) return false;
            return full.Count(c => c == '\\') >= 2;
        }
        catch { return false; }
    }

    private static long FolderSize(string dir)
    {
        try { return new DirectoryInfo(dir).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => { try { return f.Length; } catch { return 0L; } }); }
        catch { return 0; }
    }

    // ── Koš za smeće (SHFileOperation s FOF_ALLOWUNDO) ──
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string pTo;
        public ushort fFlags;
        public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref SHFILEOPSTRUCT op);

    private static bool RecycleDelete(string path)
    {
        const uint FO_DELETE = 3;
        const ushort FOF_SILENT = 0x4, FOF_NOCONFIRMATION = 0x10, FOF_ALLOWUNDO = 0x40, FOF_NOERRORUI = 0x400;
        var op = new SHFILEOPSTRUCT { wFunc = FO_DELETE, pFrom = path + "\0\0", fFlags = FOF_SILENT | FOF_NOCONFIRMATION | FOF_ALLOWUNDO | FOF_NOERRORUI };
        try { return SHFileOperation(ref op) == 0 && !op.fAnyOperationsAborted; } catch { return false; }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern bool MoveFileEx(string existing, string newName, int flags);

    private static void ScheduleDelete(string dir)
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)) MoveFileEx(f, null, 4);
            foreach (var d in Directory.EnumerateDirectories(dir, "*", SearchOption.AllDirectories).OrderByDescending(x => x.Length)) MoveFileEx(d, null, 4);
            MoveFileEx(dir, null, 4);
        }
        catch { }
    }
}
