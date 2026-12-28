using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using CleanWe.Core;
using Microsoft.Win32;

namespace CleanWe.Providers;

/// <summary>
/// Dodatni izvori instaliranih programa: Windows Installer, Upravljačka ploča, profili neprijavljenih korisnika,
/// Store za sve korisnike i ugrađeni paketi, neregistrirani (portable) programi, dijelovi Windowsa i paketi drivera.
/// </summary>
public sealed partial class UninstallProvider
{
    public static string LastStats { get; private set; } = "";

    internal static string NormName(string s) => Regex.Replace((s ?? "").ToLowerInvariant(), @"[^a-z0-9]", "");

    // ───────── Windows Installer (svi MSI proizvodi, svi korisnici) ─────────

    [DllImport("msi.dll", CharSet = CharSet.Unicode)]
    private static extern int MsiQueryProductState(string product);

    public static bool MsiInstalled(string code)
    {
        try { return MsiQueryProductState(code) == 5; } catch { return false; } // 5 = INSTALLSTATE_DEFAULT
    }

    private static async Task<List<Entry>> ScanMsiAsync()
    {
        var ps = "$i = New-Object -ComObject WindowsInstaller.Installer; $B=[Reflection.BindingFlags]; " +
                 "$all = $i.GetType().InvokeMember('ProductsEx', $B::GetProperty, $null, $i, @('', '', 7)); " +
                 "foreach ($p in $all) { try { " +
                 "  $t=$p.GetType(); $code=$t.InvokeMember('ProductCode',$B::InvokeMethod,$null,$p,$null); " +
                 "  function P($n) { try { $t.InvokeMember('InstallProperty',$B::InvokeMethod,$null,$p,@($n)) } catch { '' } }; " +
                 "  $code + '¦' + (P 'ProductName') + '¦' + (P 'VersionString') + '¦' + (P 'Publisher') + '¦' + (P 'InstallLocation') + '¦' + (P 'InstallDate') " +
                 "} catch {} }";
        var r = await Proc.PowerShellAsync(ps, 180);
        var list = new List<Entry>();
        foreach (var l in r.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var p = l.Split('¦');
            if (p.Length < 6 || string.IsNullOrWhiteSpace(p[1]) || !p[0].StartsWith("{")) continue;
            DateTime? inst = DateTime.TryParseExact(p[5], "yyyyMMdd", null, System.Globalization.DateTimeStyles.None, out var dt) ? dt : null;
            list.Add(new Entry
            {
                Kind = "msi", Source = "Windows Installer", Name = p[1].Trim(), Version = p[2], Publisher = p[3],
                InstallLocation = string.IsNullOrWhiteSpace(p[4]) ? null : p[4].Trim('"', ' ').TrimEnd('\\'),
                Installed = inst, Msi = true, MsiCode = p[0], Installer = "MSI (Windows Installer)",
                Uninstall = $"MsiExec.exe /X{p[0]}"
            });
        }
        return list;
    }

    // ───────── Upravljačka ploča → Programi i značajke (točno ono što ona prikazuje) ─────────

    private const string CpFolder = "::{26EE0668-A00A-44D7-9371-BEB064C98683}\\8\\::{7B81BE6A-CE2B-4676-A29E-EB907A5126C5}";

    internal static async Task<List<Entry>> ScanControlPanelAsync()
    {
        var ps = $"$f = (New-Object -ComObject Shell.Application).NameSpace('{CpFolder}'); " +
                 "if ($f) { $cols = @{}; for ($c = 0; $c -lt 12; $c++) { $cols[$f.GetDetailsOf($null, $c)] = $c }; " +
                 "foreach ($it in $f.Items()) { $it.Name + '¦' + $f.GetDetailsOf($it, 1) + '¦' + $f.GetDetailsOf($it, 3) + '¦' + $f.GetDetailsOf($it, 4) } }";
        var r = await Proc.PowerShellAsync(ps, 120);
        var list = new List<Entry>();
        foreach (var l in r.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var p = l.Split('¦');
            if (p.Length < 1 || string.IsNullOrWhiteSpace(p[0])) continue;
            list.Add(new Entry { Kind = "cp", Source = "Upravljačka ploča", Name = p[0].Trim(), Publisher = p.Length > 1 ? p[1] : null, Version = p.Length > 3 ? p[3] : null, Installer = "Upravljačka ploča" });
        }
        return list;
    }

    private static async Task<bool> InControlPanelAsync(string name)
    {
        var r = await Proc.PowerShellAsync($"$f = (New-Object -ComObject Shell.Application).NameSpace('{CpFolder}'); if ($f) {{ foreach ($it in $f.Items()) {{ if ($it.Name -eq {Proc.Quote(name)}) {{ 'YES' }} }} }}", 60);
        return r.Output.Contains("YES");
    }

    private static async Task UninstallViaControlPanelAsync(Entry e, Recorder rec)
    {
        rec.Say("  Pokrećem deinstalaciju preko Upravljačke ploče…");
        var r = await Proc.PowerShellAsync(
            $"$f = (New-Object -ComObject Shell.Application).NameSpace('{CpFolder}'); $it = $null; foreach ($x in $f.Items()) {{ if ($x.Name -eq {Proc.Quote(e.Name)}) {{ $it = $x }} }}; " +
            "if (-not $it) { 'MISSING'; return }; " +
            "$v = $it.Verbs() | Where-Object { $_.Name -match 'nstal|Deinst|Ukloni|Remove|Change|Promij' } | Select-Object -First 1; " +
            "if ($v) { $v.DoIt(); 'OK' } else { $it.InvokeVerb('uninstall'); 'OK' }", 120);
        if (r.Output.Contains("MISSING")) { rec.Say("  Program više nije na popisu Upravljačke ploče."); return; }
        var sw = System.Diagnostics.Stopwatch.StartNew();
        await Task.Delay(4000);
        while (sw.Elapsed < TimeSpan.FromMinutes(20) && await InControlPanelAsync(e.Name))
        {
            var helpers = System.Diagnostics.Process.GetProcesses().Any(x =>
            {
                try { var n = x.ProcessName.ToLowerInvariant(); return HelperNames.Any(h => n.StartsWith(h)) || n == "msiexec"; } catch { return false; }
            });
            if (!helpers && sw.Elapsed > TimeSpan.FromSeconds(30)) break;
            await Task.Delay(3000);
        }
    }

    // ───────── Profili korisnika koji nisu prijavljeni ─────────

    private static void ScanOfflineProfiles(Action<RegistryHive, RegistryView, string> scan)
    {
        try
        {
            using var pl = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList");
            if (pl == null) return;
            using var users = RegistryKey.OpenBaseKey(RegistryHive.Users, RegistryView.Registry64);
            var loaded = users.GetSubKeyNames().ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var sid in pl.GetSubKeyNames().Where(s => s.StartsWith("S-1-5-21") && !loaded.Contains(s)))
            {
                string path;
                using (var k = pl.OpenSubKey(sid)) path = k?.GetValue("ProfileImagePath") as string;
                if (string.IsNullOrEmpty(path)) continue;
                var dat = Path.Combine(Environment.ExpandEnvironmentVariables(path), "NTUSER.DAT");
                if (!File.Exists(dat)) continue;
                var mount = "cleanWe_" + sid.Replace("-", "_");
                var r = Proc.RunAsync("reg.exe", $"load \"HKU\\{mount}\" \"{dat}\"", 60).GetAwaiter().GetResult();
                if (!r.Ok) continue;
                try { scan(RegistryHive.Users, RegistryView.Registry64, mount + @"\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"); }
                finally
                {
                    GC.Collect(); GC.WaitForPendingFinalizers();
                    Proc.RunAsync("reg.exe", $"unload \"HKU\\{mount}\"", 60).GetAwaiter().GetResult();
                }
            }
        }
        catch (Exception ex) { Log.Error("Offline profiles", ex); }
    }

    // ───────── Store: svi korisnici i ugrađeni (provisioned) paketi ─────────

    private static async Task<List<Entry>> ScanStoreAllUsersAsync(HashSet<string> knownFamilies)
    {
        var ps = "Get-AppxPackage -AllUsers -ErrorAction SilentlyContinue | Where-Object { -not $_.IsFramework -and -not $_.NonRemovable -and $_.SignatureKind -ne 'System' -and -not $_.IsResourcePackage } | " +
                 "ForEach-Object { 'PKG¦' + $_.Name + '¦' + $_.PackageFullName + '¦' + $_.PackageFamilyName + '¦' + $_.Version + '¦' + $_.Publisher }; " +
                 "Get-AppxProvisionedPackage -Online -ErrorAction SilentlyContinue | ForEach-Object { 'PROV¦' + $_.DisplayName + '¦' + $_.PackageName + '¦' + $_.Version }";
        var r = await Proc.PowerShellAsync(ps, 180);
        var list = new List<Entry>();
        foreach (var l in r.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var p = l.Split('¦');
            if (p[0] == "PKG" && p.Length >= 6 && !knownFamilies.Contains(p[3]))
            {
                var pub = Regex.Match(p[5], @"O=([^,]+)").Groups[1].Value.Trim('"');
                list.Add(new Entry { Kind = "store", Store = true, AllUsers = true, Source = "Microsoft Store (drugi korisnik)", Name = Pretty(p[1]), Package = p[2], Family = p[3], Version = p[4], Publisher = pub, Installer = "Microsoft Store" });
                knownFamilies.Add(p[3]);
            }
            else if (p[0] == "PROV" && p.Length >= 4)
            {
                list.Add(new Entry { Kind = "provisioned", Store = true, Source = "Ugrađeni paket (za nove korisnike)", Name = Pretty(p[1]) + " (ugrađeni paket)", Package = p[2], Version = p[3], Installer = "Ugrađeni Appx paket" });
            }
        }
        return list;
    }

    private static string Pretty(string pkgName)
    {
        var s = pkgName.Contains('.') ? pkgName[(pkgName.IndexOf('.') + 1)..] : pkgName;
        if (pkgName.StartsWith("Microsoft.", StringComparison.OrdinalIgnoreCase)) s = pkgName["Microsoft.".Length..];
        return Regex.Replace(s, @"(?<=[a-z])(?=[A-Z])", " ");
    }

    // ───────── Neregistrirani (portable) programi ─────────

    private static readonly string[] SkipFolders =
    {
        "common files", "windows", "microsoft", "windowsapps", "modifiablewindowsapps", "internet explorer", "reference assemblies", "msbuild", "dotnet",
        "packagemanagement", "windowspowershell", "uninstall information", "microsoft.net", "windows defender", "windows defender advanced threat protection",
        "windows mail", "windows media player", "windows nt", "windows photo viewer", "windows sidebar", "windows security", "windows kits", "iis", "iis express",
        "program files", "program files (x86)", "programdata", "users", "perflogs", "recovery", "system volume information", "$recycle.bin", "$windows.~bt",
        "$windows.~ws", "$winreagent", "intel", "amd", "nvidia", "onedrivetemp", "inetpub", "drivers", "config.msi", "documents and settings", "msocache",
        "cleanwe", "temp", "tmp", "boot", "efi", "xboxgames", "windows.old", "esd", "swsetup", "dell", "hp", "lenovo"
    };

    /// <summary>Mapa izravno na korijenu diska (npr. C:\\Python312) koja nije sustavska.</summary>
    private static bool IsSafeTopLevel(string dir)
    {
        try
        {
            var full = Path.GetFullPath(dir).TrimEnd('\\');
            var parent = Path.GetDirectoryName(full);
            if (parent == null || parent.TrimEnd('\\').Length > 2) return false;
            var leaf = Path.GetFileName(full).ToLowerInvariant();
            if (SkipFolders.Contains(leaf) || leaf.StartsWith("$") || leaf.StartsWith("windows") || leaf.StartsWith("program")) return false;
            var exeDir = Path.GetDirectoryName(Paths.ExePath);
            return exeDir == null || !exeDir.StartsWith(full, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    private static List<Entry> ScanPortable(List<Entry> known)
    {
        var list = new List<Entry>();
        var locs = known.Where(k => !string.IsNullOrEmpty(k.InstallLocation)).Select(k => k.InstallLocation.TrimEnd('\\')).ToList();
        var names = known.SelectMany(k => new[] { NormName(Leftovers.CleanName(k.Name)), NormName(Leftovers.CleanPublisher(k.Publisher)) }).Where(n => n.Length >= 3).ToHashSet();
        var sysDrive = Path.GetPathRoot(Environment.SystemDirectory)!;
        var roots = new List<(string path, bool topLevel)>
        {
            (Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), false),
            (Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), false),
            (Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"), false),
            (Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "scoop", "apps"), false),
            (sysDrive, true)
        };
        foreach (var (root, top) in roots.Where(r => Directory.Exists(r.path)).Distinct())
        {
            string[] dirs;
            try { dirs = Directory.GetDirectories(root); } catch { continue; }
            foreach (var d in dirs)
            {
                try
                {
                    var leaf = Path.GetFileName(d);
                    var ln = leaf.ToLowerInvariant();
                    if (SkipFolders.Contains(ln) || ln.StartsWith("$") || ln.StartsWith("windows") || ln.StartsWith("microsoft")) continue;
                    if ((new DirectoryInfo(d).Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                    var dt = d.TrimEnd('\\');
                    if (locs.Any(l => l.Equals(dt, StringComparison.OrdinalIgnoreCase) || l.StartsWith(dt + "\\", StringComparison.OrdinalIgnoreCase) || dt.StartsWith(l + "\\", StringComparison.OrdinalIgnoreCase))) continue;
                    var nl = NormName(leaf);
                    if (nl.Length < 3 || names.Any(n => n == nl || (n.Length >= 5 && (nl.StartsWith(n) || n.StartsWith(nl) && nl.Length >= 5)))) continue;
                    var exes = Directory.EnumerateFiles(d, "*.exe", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 1, IgnoreInaccessible = true }).Take(30).ToList();
                    if (exes.Count == 0) continue;
                    var main = exes.OrderBy(x => x.Count(c => c == '\\')).ThenByDescending(x => new FileInfo(x).Length).First();
                    string company = null, product = null;
                    try { var vi = System.Diagnostics.FileVersionInfo.GetVersionInfo(main); company = vi.CompanyName?.Trim(); product = vi.ProductName?.Trim(); } catch { }
                    long size = 0; // veličina se ne računa pri učitavanju (bilo bi presporo za velike mape)
                    list.Add(new Entry
                    {
                        Kind = "portable", Source = top ? "Neregistriran program (na disku C:)" : "Neregistriran program (bez instalacije)",
                        Name = string.IsNullOrWhiteSpace(product) || product.Length > 60 || product.Contains("Operating System") || NormName(product) == NormName(leaf) ? leaf : $"{leaf} — {product}", Publisher = company,
                        InstallLocation = d, Size = size, Installer = "Bez instalacije (portable ili ostatak)"
                    });
                }
                catch { }
            }
        }
        return list;
    }

    // ───────── Dijelovi Windowsa i paketi drivera ─────────

    private static readonly Dictionary<string, string> FeatureNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Internet-Explorer-Optional-amd64"] = "Internet Explorer 11", ["WindowsMediaPlayer"] = "Windows Media Player (stari)", ["MediaPlayback"] = "Značajke medija",
        ["Printing-XPSServices-Features"] = "XPS ispis", ["WorkFolders-Client"] = "Radne mape (Work Folders)", ["SMB1Protocol"] = "SMB 1.0 (zastarjelo dijeljenje datoteka)",
        ["MicrosoftWindowsPowerShellV2Root"] = "Windows PowerShell 2.0", ["Microsoft-Hyper-V-All"] = "Hyper-V", ["VirtualMachinePlatform"] = "Platforma virtualnih strojeva",
        ["Microsoft-Windows-Subsystem-Linux"] = "Windows podsustav za Linux (WSL)", ["Containers-DisposableClientVM"] = "Windows Sandbox", ["TelnetClient"] = "Telnet klijent",
        ["TFTP"] = "TFTP klijent", ["NetFx3"] = ".NET Framework 3.5", ["Recall"] = "Windows Recall", ["Microsoft-RemoteDesktopConnection"] = "Udaljena radna površina (klijent)",
        ["FaxServicesClientPackage"] = "Windows faks i skeniranje", ["Printing-Foundation-InternetPrinting-Client"] = "Internetski ispis"
    };

    private static readonly string[] CapabilitySkip = { "Language.", "Microsoft.Windows.Ethernet.Client", "Microsoft.Windows.Wifi.Client", "OneCoreUAP.OneSync", "DirectX.Configuration.Database", "Windows.Kernel", "Microsoft.OneCore", "Rsat.", "ServerCore." };

    private static async Task<List<Entry>> ScanWindowsPartsAsync()
    {
        var feats = string.Join(",", FeatureNames.Keys.Select(Proc.Quote));
        var ps = "Get-WindowsCapability -Online -ErrorAction SilentlyContinue | Where-Object State -eq 'Installed' | ForEach-Object { 'CAP¦' + $_.Name }; " +
                 $"$want=@({feats}); Get-WindowsOptionalFeature -Online -ErrorAction SilentlyContinue | Where-Object {{ $_.State -eq 'Enabled' -and $want -contains $_.FeatureName }} | ForEach-Object {{ 'FEAT¦' + $_.FeatureName }}; " +
                 "Get-WindowsDriver -Online -ErrorAction SilentlyContinue | ForEach-Object { 'DRV¦' + $_.Driver + '¦' + $_.ProviderName + '¦' + $_.ClassName + '¦' + $_.Version + '¦' + $_.OriginalFileName + '¦' + $_.Date }";
        var r = await Proc.PowerShellAsync(ps, 300);
        var list = new List<Entry>();
        foreach (var l in r.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var p = l.Split('¦');
            switch (p[0])
            {
                case "CAP" when p.Length >= 2 && !CapabilitySkip.Any(s => p[1].StartsWith(s, StringComparison.OrdinalIgnoreCase)):
                {
                    var nm = p[1].Split("~~~")[0];
                    nm = Regex.Replace(nm.Replace("Microsoft.Windows.", "").Replace("App.", "").Replace("Browser.", "").Replace("Media.", "").Replace("Print.", "").Replace("Hello.", "Windows Hello "), @"(?<=[a-z])(?=[A-Z])", " ").Replace('.', ' ');
                    list.Add(new Entry { Kind = "capability", Source = "Dodatna značajka Windowsa", Name = nm.Trim() + " (značajka Windowsa)", Capability = p[1], Publisher = "Microsoft", Installer = "Dodatna značajka (Windows Capability)" });
                    break;
                }
                case "FEAT" when p.Length >= 2:
                    list.Add(new Entry { Kind = "feature", Source = "Komponenta sustava Windows", Name = (FeatureNames.TryGetValue(p[1], out var fn) ? fn : p[1]) + " (komponenta Windowsa)", Feature = p[1], Publisher = "Microsoft", Installer = "Komponenta sustava (Optional Feature)" });
                    break;
                case "DRV" when p.Length >= 7:
                    list.Add(new Entry
                    {
                        Kind = "driver", Source = "Paket drivera", Name = $"{p[2]} · {p[3]} driver ({Path.GetFileName(p[5])})", DriverInf = p[1], Publisher = p[2], Version = p[4],
                        Installed = DateTime.TryParse(p[6], out var dd) ? dd : null, Installer = "Paket drivera (spremište drivera)"
                    });
                    break;
            }
        }
        return list;
    }

    private static async Task UninstallSpecialAsync(Entry e, Recorder rec)
    {
        switch (e.Kind)
        {
            case "capability":
            {
                rec.Say($"  Uklanjam značajku Windowsa {e.Capability}…");
                var r = await Proc.PowerShellAsync($"Remove-WindowsCapability -Online -Name {Proc.Quote(e.Capability)} -ErrorAction Stop | Out-Null; 'OK'", 1800, l => rec.Say("    " + l));
                if (!r.Output.Contains("OK")) throw new Exception("Značajka nije uklonjena: " + r.Output.Trim());
                rec.UndoPowerShell($"Add-WindowsCapability -Online -Name {Proc.Quote(e.Capability)} | Out-Null");
                rec.Say("  ✓ Uklonjeno (može tražiti ponovno pokretanje).");
                break;
            }
            case "feature":
            {
                rec.Say($"  Isključujem komponentu {e.Feature}…");
                var r = await Proc.PowerShellAsync($"Disable-WindowsOptionalFeature -Online -FeatureName {Proc.Quote(e.Feature)} -NoRestart -ErrorAction Stop | Out-Null; 'OK'", 1800, l => rec.Say("    " + l));
                if (!r.Output.Contains("OK")) throw new Exception("Komponenta nije isključena: " + r.Output.Trim());
                rec.UndoPowerShell($"Enable-WindowsOptionalFeature -Online -FeatureName {Proc.Quote(e.Feature)} -NoRestart | Out-Null");
                rec.Say("  ✓ Isključeno (potrebno je ponovno pokretanje).");
                break;
            }
            case "driver":
            {
                var dir = Path.Combine(Paths.Backups, "Drivers", DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Path.GetFileNameWithoutExtension(e.DriverInf));
                Directory.CreateDirectory(dir);
                await Proc.CmdAsync($"pnputil /export-driver {e.DriverInf} \"{dir}\"", 300);
                var r = await Proc.CmdAsync($"pnputil /delete-driver {e.DriverInf} /uninstall", 600, l => rec.Say("    " + l));
                rec.UndoCommand($"pnputil /add-driver \"{Path.Combine(dir, "*.inf")}\" /subdirs /install");
                if (!r.Ok) throw new Exception("Paket drivera nije uklonjen (možda ga koristi uređaj). Kopija je spremljena.");
                rec.Say($"  ✓ Paket drivera {e.DriverInf} je uklonjen (kopija: {dir}).");
                break;
            }
            case "provisioned":
            {
                var r = await Proc.PowerShellAsync($"Remove-AppxProvisionedPackage -Online -PackageName {Proc.Quote(e.Package)} -AllUsers -ErrorAction Stop | Out-Null; 'OK'", 600);
                if (!r.Output.Contains("OK")) throw new Exception("Ugrađeni paket nije uklonjen: " + r.Output.Trim());
                rec.Say("  ✓ Ugrađeni paket je uklonjen — novi korisnici ga više neće dobiti.");
                rec.NotReversible("Ugrađeni paket se vraća ponovnom instalacijom aplikacije iz Microsoft Storea.");
                break;
            }
            case "portable":
            {
                Leftovers.KillFrom(new[] { e.InstallLocation }, rec);
                var list = await Leftovers.FindAsync(e, _all);
                if (!list.Any(l => l.Kind == "folder" && l.Path.Equals(e.InstallLocation, StringComparison.OrdinalIgnoreCase)) && (Leftovers.IsSafeFolder(e.InstallLocation) || IsSafeTopLevel(e.InstallLocation)))
                    list.Insert(0, new Leftover { Kind = "folder", Path = e.InstallLocation, Detail = "mapa programa", Size = e.Size });
                foreach (var l in list) rec.Say($"    • {l.Detail}: {l.Path}{(l.Size > 0 ? " (" + Text.Size(l.Size) + ")" : "")}");
                await Leftovers.DeleteAsync(list, e.InstallLocation, rec);
                if (Directory.Exists(e.InstallLocation)) throw new Exception("Mapa programa nije uklonjena (zaštićena ili zaključana).");
                rec.Say("  ✓ Program i njegovi ostaci su uklonjeni (mape su u Košu za smeće).");
                break;
            }
        }
    }
}
