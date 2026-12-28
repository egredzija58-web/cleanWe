using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using CleanWe.Core;
using Microsoft.Win32;

namespace CleanWe.Providers;

/// <summary>
/// Deinstalacija: klasični programi (svi ključevi Uninstall, 64/32-bitni, sustav i korisnik) i aplikacije iz Microsoft Storea.
/// Nakon deinstalacije cleanWe provjerava je li program stvarno uklonjen i po želji čisti ostatke.
/// </summary>
public sealed partial class UninstallProvider : ICategoryProvider
{
    public string Id => "uninstall";
    public string Name => "Uninstall";
    public string Group => "Čišćenje";
    public string Icon => "M4 4h16v16H4zM8 12h8";
    public string Description => "Baš sve što je instalirano: programi iz registra (svi korisnici, i neprijavljeni), Windows Installer, Upravljačka ploča, Microsoft Store (svi korisnici i ugrađeni paketi), neregistrirani programi, dijelovi Windowsa i paketi drivera. Uz svaku stavku piše odakle je pronađena. Polje za pretragu je iznad popisa.";

    private static List<Entry> _all = new();

    public sealed class Entry
    {
        public string Name, Publisher, Version, Uninstall, Quiet, KeyPath, InstallLocation, DisplayIcon;
        public long Size;
        public DateTime? Installed;
        public bool Msi, Store, Component, AllUsers, NoUninstall;
        public string Kind = "arp", Source = "Registar", Capability, Feature, DriverInf;
        public string Package, Family, Installer; // Installer: MSI, Inno Setup, NSIS, InstallShield, Store, nepoznato
        public string MsiCode;
    }

    private static readonly string[] Bloat = { "mcafee", "norton", "wildtangent", "booking.com", "candy crush", "dropbox promotion", "expressvpn", "avast", "avg ", "wps office", "kingsoft", "hp support", "dell supportassist", "lenovo vantage", "acer care", "asus giftbox", "segurazo", "driver booster", "pc app store", "onelaunch", "webcompanion", "bytefence" };

    // ─────────────── Popis ───────────────

    public async Task<List<ItemModel>> LoadAsync()
    {
        var entries = await Task.Run(ScanRegistry);
        int reg = entries.Count, msi = 0, cp = 0, store = 0, port = 0, parts = 0;
        var names = entries.Select(e => NormName(e.Name)).ToHashSet();
        var codes = entries.Where(e => e.MsiCode != null).Select(e => e.MsiCode.ToUpperInvariant()).ToHashSet();

        // Sporiji izvori se čitaju istovremeno
        var tMsi = SafeTask(ScanMsiAsync, "MSI");
        var tStore = SafeTask(ScanStoreAsync, "Store apps");
        var tCp = SafeTask(ScanControlPanelAsync, "Control Panel");
        var tParts = Warmup();

        try
        {
            foreach (var m in await tMsi)
                if (!codes.Contains(m.MsiCode.ToUpperInvariant()) && names.Add(NormName(m.Name))) { entries.Add(m); msi++; codes.Add(m.MsiCode.ToUpperInvariant()); }
        }
        catch (Exception ex) { Log.Error("MSI", ex); }

        try
        {
            var st = await tStore;
            entries.AddRange(st); store += st.Count;
            var fams = st.Select(x => x.Family).Where(f => f != null).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var more = await ScanStoreAllUsersAsync(fams);
            entries.AddRange(more); store += more.Count;
            foreach (var x in st.Concat(more)) names.Add(NormName(x.Name));
        }
        catch (Exception ex) { Log.Error("Store apps", ex); }

        try
        {
            foreach (var c in await tCp)
                if (names.Add(NormName(c.Name))) { entries.Add(c); cp++; }
        }
        catch (Exception ex) { Log.Error("Control Panel", ex); }

        try { var pt = await Task.Run(() => ScanPortable(entries)); entries.AddRange(pt); port = pt.Count; } catch (Exception ex) { Log.Error("Portable", ex); }
        { var wp = await tParts; entries.AddRange(wp); parts = wp.Count; }

        _all = entries;
        _parts = null; Warmup(); // svježi podaci za sljedeće otvaranje, u pozadini
        LastStats = $"registar {reg}, Windows Installer +{msi}, Microsoft Store {store}, Upravljačka ploča +{cp}, neregistrirani {port}, dijelovi Windowsa i driveri {parts}";
        Log.Write("Uninstall izvori: " + LastStats);

        int Rank(Entry e) => e.Kind switch { "arp" when e.Component => 6, "arp" or "msi" or "cp" => 0, "store" => 1, "portable" => 2, "provisioned" => 3, "capability" or "feature" => 4, "driver" => 5, _ => 7 };
        return entries
            .GroupBy(e => e.Kind + "|" + e.Name, StringComparer.OrdinalIgnoreCase).Select(g => g.OrderBy(e => e.Component).ThenByDescending(e => e.Size).First())
            .OrderBy(Rank).ThenBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(ToItem).ToList();
    }

    private static List<Entry> ScanRegistry()
    {
        var list = new List<Entry>();
        void Scan(RegistryHive hive, RegistryView view, string path)
        {
            using var root = RegistryKey.OpenBaseKey(hive, view);
            using var k = root.OpenSubKey(path);
            if (k == null) return;
            foreach (var sub in k.GetSubKeyNames())
            {
                try
                {
                    using var e = k.OpenSubKey(sub);
                    if (e == null) continue;
                    var name = (e.GetValue("DisplayName") as string)?.Trim();
                    var un = e.GetValue("UninstallString") as string;
                    var quiet = e.GetValue("QuietUninstallString") as string;
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    var noUninstall = string.IsNullOrWhiteSpace(un) && string.IsNullOrWhiteSpace(quiet);
                    var component = e.GetValue("SystemComponent") is int sc && sc == 1;
                    if (e.GetValue("ParentKeyName") != null) continue; // dio drugog programa (ažuriranja)
                    var rt = e.GetValue("ReleaseType") as string ?? "";
                    if (rt.Contains("Update", StringComparison.OrdinalIgnoreCase) || rt.Contains("Hotfix", StringComparison.OrdinalIgnoreCase)) continue;

                    DateTime? inst = null;
                    if (e.GetValue("InstallDate") is string d && DateTime.TryParseExact(d, "yyyyMMdd", null, System.Globalization.DateTimeStyles.None, out var dt)) inst = dt;
                    var msi = (e.GetValue("WindowsInstaller") is int wi && wi == 1) || (un ?? "").Contains("msiexec", StringComparison.OrdinalIgnoreCase);
                    var code = Regex.Match(sub + " " + un, @"\{[0-9A-Fa-f\-]{36}\}").Value;
                    var entry = new Entry
                    {
                        Name = name, Publisher = e.GetValue("Publisher") as string, Version = e.GetValue("DisplayVersion") as string,
                        Uninstall = un, Quiet = quiet, KeyPath = Reg.Join(hive, path + "\\" + sub),
                        InstallLocation = (e.GetValue("InstallLocation") as string)?.Trim('"', ' '),
                        DisplayIcon = e.GetValue("DisplayIcon") as string,
                        Size = (e.GetValue("EstimatedSize") is int kb ? kb : 0) * 1024L, Installed = inst,
                        Msi = msi, MsiCode = string.IsNullOrEmpty(code) ? null : code, Component = component, NoUninstall = noUninstall && !(msi && !string.IsNullOrEmpty(code)),
                        Source = hive == RegistryHive.LocalMachine ? (view == RegistryView.Registry32 ? "Registar · svi korisnici (32-bitni)" : "Registar · svi korisnici")
                               : hive == RegistryHive.CurrentUser ? "Registar · trenutni korisnik" : "Registar · drugi korisnik"
                    };
                    entry.Installer = DetectInstaller(entry);
                    if (string.IsNullOrEmpty(entry.InstallLocation))
                    {
                        try
                        {
                            var exe = StartupProvider.ExtractExe(un ?? quiet);
                            if (exe != null && !msi && Path.IsPathRooted(exe)) entry.InstallLocation = Path.GetDirectoryName(exe);
                        }
                        catch { }
                    }
                    list.Add(entry);
                }
                catch (Exception ex) { Log.Write($"Uninstall: preskočen zapis {sub}: {ex.Message}"); }
            }
        }
        const string u = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
        Scan(RegistryHive.LocalMachine, RegistryView.Registry64, u);
        Scan(RegistryHive.LocalMachine, RegistryView.Registry32, u);
        Scan(RegistryHive.CurrentUser, RegistryView.Registry64, u); // HKCU nema zasebni 32-bitni pogled
        // Programi instalirani za druge korisnike (npr. kad je cleanWe pokrenut pod drugim administratorom)
        try
        {
            using var users = RegistryKey.OpenBaseKey(RegistryHive.Users, RegistryView.Registry64);
            var me = System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value;
            foreach (var sid in users.GetSubKeyNames().Where(s => s.StartsWith("S-1-5-21") && !s.EndsWith("_Classes") && s != me))
                Scan(RegistryHive.Users, RegistryView.Registry64, sid + "\\" + u);
        }
        catch { }
        ScanOfflineProfiles(Scan); // korisnici koji trenutno nisu prijavljeni
        // Isti program može biti upisan na više mjesta; zadrži jedan zapis.
        return list.GroupBy(x => (x.Name + "|" + (x.Uninstall ?? x.Quiet)).ToLowerInvariant()).Select(g => g.First()).ToList();
    }

    private static async Task<List<Entry>> ScanStoreAsync()
    {
        // Aplikacije iz Storea koje korisnik može ukloniti (bez frameworka, sustavskih i neuklonjivih paketa).
        var ps = "$names=@{}; Get-StartApps | ForEach-Object { $names[$_.AppID.Split('!')[0]] = $_.Name }; " +
                 "Get-AppxPackage -ErrorAction SilentlyContinue | Where-Object { -not $_.IsFramework -and -not $_.NonRemovable -and $_.SignatureKind -ne 'System' -and -not $_.IsResourcePackage } | " +
                 "ForEach-Object { $n = $names[$_.PackageFamilyName]; " +
                 "  if (-not $n) { try { $m = (Get-AppxPackageManifest -Package $_.PackageFullName -ErrorAction Stop).Package.Properties.DisplayName; if ($m -and $m -notlike 'ms-resource*') { $n = $m } } catch {} }; " +
                 "  if (-not $n) { $n = $_.Name }; " +
                 "  $_.Name + '|' + $_.PackageFullName + '|' + $_.PackageFamilyName + '|' + $_.Version + '|' + $_.Publisher + '|' + $n + '|' + $_.InstallLocation }";
        var r = await Proc.PowerShellAsync(ps, 240);
        var list = new List<Entry>();
        foreach (var line in r.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var p = line.Split('|');
            if (p.Length < 7) continue;
            var pub = Regex.Match(p[4], @"O=([^,]+)").Groups[1].Value.Trim('"');
            list.Add(new Entry
            {
                Name = p[5], Package = p[1], Family = p[2], Version = p[3], Publisher = string.IsNullOrEmpty(pub) ? p[4] : pub,
                InstallLocation = p[6], Store = true, Installer = "Microsoft Store", Kind = "store", Source = "Microsoft Store"
            });
        }
        return list;
    }

    private static string DetectInstaller(Entry e)
    {
        if (e.Msi) return "MSI (Windows Installer)";
        if (string.IsNullOrEmpty(e.Uninstall) && string.IsNullOrEmpty(e.Quiet)) return "bez deinstalacijskog programa";
        var exe = StartupProvider.ExtractExe(e.Uninstall ?? e.Quiet);
        var file = Path.GetFileName(exe ?? "").ToLowerInvariant();
        if (Regex.IsMatch(file, @"^unins\d{3}\.exe$")) return "Inno Setup";
        if ((e.Uninstall ?? "").Contains("InstallShield", StringComparison.OrdinalIgnoreCase)) return "InstallShield";
        try
        {
            if (exe != null && File.Exists(exe))
            {
                using var f = File.OpenRead(exe);
                var buf = new byte[Math.Min(f.Length, 4 * 1024 * 1024)];
                var n = f.Read(buf, 0, buf.Length);
                var text = Encoding.ASCII.GetString(buf, 0, n);
                if (text.Contains("Nullsoft")) return "NSIS";
                if (text.Contains("Inno Setup")) return "Inno Setup";
                if (text.Contains("InstallShield")) return "InstallShield";
            }
        }
        catch { }
        return "nepoznato";
    }

    private static bool SupportsSilent(Entry e) =>
        e.Store || e.Msi || !string.IsNullOrEmpty(e.Quiet) || e.Installer is "Inno Setup" or "NSIS";

    private ItemModel ToItem(Entry e)
    {
        var low = e.Name.ToLowerInvariant();
        var bloat = Bloat.Any(b => low.Contains(b));
        var risky = low.Contains("microsoft edge") || low.Contains("visual c++") || low.Contains(".net") || low.Contains("directx")
                    || low.Contains("nvidia graphics driver") || low.Contains("intel(r) management") || low.Contains("windows sdk");
        var size = Text.Size(e.Size);
        var sub = string.Join(" · ", new[] { e.Source, size, e.Publisher }.Where(s => !string.IsNullOrEmpty(s)));
        var silent = SupportsSilent(e) && !e.NoUninstall && e.Kind is "arp" or "msi" or "store";
        var special = e.Kind is "capability" or "feature" or "driver" or "provisioned" or "portable";

        var choices = new List<ChoiceModel>();
        if (special)
        {
            var label = e.Kind switch
            {
                "capability" => "Ukloni značajku Windowsa", "feature" => "Isključi komponentu Windowsa", "driver" => "Ukloni paket drivera",
                "provisioned" => "Ukloni ugrađeni paket", _ => "Obriši program i ostatke"
            };
            var subText = e.Kind switch
            {
                "capability" => "Uklanja se preko Windowsa (Remove-WindowsCapability); može se ponovno dodati.",
                "feature" => "Isključuje se preko Windowsa; može se ponovno uključiti. Potrebno je ponovno pokretanje.",
                "driver" => "Prije uklanjanja sprema se kopija drivera, pa se može vratiti.",
                "provisioned" => "Novi korisnici računala više neće automatski dobiti ovu aplikaciju.",
                _ => "Program nema deinstalacijski program: cleanWe briše njegovu mapu (u Koš za smeće) i sve ostatke u registru, pokretanju i drugdje."
            };
            choices.Add(new() { Id = "special", Label = label, Sub = subText, Badge = e.Kind is "portable" or "provisioned" ? null : "Oprez", Tone = "warn" });
        }
        else
        {
            if (silent) choices.Add(new() { Id = "silent", Label = "Tiha deinstalacija", Sub = "Program se uklanja bez prozora i pitanja.", Badge = "Preporučeno", Tone = "ok" });
            if (!e.Store && !e.NoUninstall) choices.Add(new() { Id = "normal", Label = e.Kind == "cp" ? "Deinstaliraj preko Upravljačke ploče" : "Otvori deinstalacijski program", Sub = "Pokreće se programov vlastiti čarobnjak za deinstalaciju. cleanWe čeka da ga dovršite." });
        }
        if (!special) choices.Add(new() { Id = "clean", Label = "Deinstaliraj i očisti sve ostatke", Sub = "Nakon deinstalacije pretražuje Program Files, ProgramData, AppData, Temp, registar, servise, zakazane zadatke, pokretanje i vatrozid te briše sve što je ostalo od programa. Mape idu u Koš za smeće, a ključevi registra se spremaju.", Badge = "Temeljito", Tone = "warn" });

        return new ItemModel
        {
            Id = "un:" + e.Kind + ":" + (e.KeyPath ?? e.Package ?? e.MsiCode ?? e.Capability ?? e.Feature ?? e.DriverInf ?? e.InstallLocation ?? e.Name), Title = e.Name, Sub = string.IsNullOrEmpty(sub) ? e.Version : sub,
            Status = "Instalirano", StatusTone = "neutral", StatusDetail = "Instalirano — može se deinstalirati.",
            Badge = bloat ? "Preporučeno ukloniti" : e.Component ? "Komponenta" : risky ? "Oprez" : "", Tone = bloat ? "ok" : "warn", Rec = bloat,
            What = e.Kind switch
                {
                    "portable" => "Program koji nije upisan kao instaliran (portable program ili ostatak nekad deinstaliranog programa). Nema deinstalacijski program, pa ga cleanWe uklanja brisanjem mape i ostataka.",
                    "capability" => "Dodatna značajka Windowsa koja se može ukloniti. Neke značajke koriste drugi programi — uklanjajte samo ono što prepoznajete.",
                    "feature" => "Komponenta sustava Windows koja se može isključiti. Isključivanje oslobađa prostor i smanjuje površinu napada.",
                    "driver" => "Paket drivera drugog proizvođača u spremištu drivera. Ako ga koristi uređaj, taj uređaj može prestati raditi do instalacije drugog drivera.",
                    "provisioned" => "Aplikacija koju Windows automatski instalira svakom novom korisniku. Uklanjanjem paketa novi korisnici je više neće dobiti.",
                    "cp" => "Program koji Upravljačka ploča prikazuje, ali nema uobičajen zapis u registru. cleanWe ga deinstalira preko same Upravljačke ploče.",
                    _ => null
                } ?? (e.NoUninstall
                ? "Program je upisan kao instaliran, ali nema deinstalacijski program. cleanWe ga uklanja brisanjem mape, unosa i svih ostataka."
                : e.Component
                ? "Sustavska komponenta: Windows je skriva s popisa programa jer je obično dio drugog programa ili drivera. Uklanjajte je samo ako znate čemu služi."
                : risky
                ? "Ovaj paket koriste drugi programi ili Windows. Uklanjanje može uzrokovati da neki programi prestanu raditi. Preporučujemo ga ostaviti ako niste sigurni."
                : bloat ? "Ovaj program obično dolazi predinstaliran, kao probna verzija ili s drugim programom. Sigurno ga je ukloniti."
                : e.Store ? "Aplikacija iz Microsoft Storea. Uklanja se za trenutnog korisnika i može se ponovno instalirati iz Storea."
                : "Uklanja program njegovim vlastitim deinstalacijskim programom. Nakon toga cleanWe provjeri je li program stvarno nestao s popisa instaliranih programa."),
            Facts = new()
            {
                new[] { "Verzija", e.Version ?? "—" },
                new[] { "Izdavač", e.Publisher ?? "—" },
                new[] { "Veličina", string.IsNullOrEmpty(size) ? "—" : size },
                new[] { "Instalirano", e.Installed.HasValue ? Text.Date(e.Installed.Value) : "—" },
                new[] { "Pronađeno u", e.Source },
                new[] { "Vrsta instalacije", e.Installer },
                new[] { "Mapa programa", string.IsNullOrEmpty(e.InstallLocation) ? "—" : e.InstallLocation },
                new[] { "Može se vratiti", e.Store ? "Da, iz Microsoft Storea" : "Ne (ponovnom instalacijom)" }
            },
            Tech = new[] { e.Store ? "Remove-AppxPackage " + e.Package : e.Quiet ?? e.Uninstall, e.KeyPath, e.Capability, e.Feature, e.DriverInf, e.MsiCode }.Where(x => !string.IsNullOrEmpty(x)).Distinct().ToList(),
            ChoiceLabel = "Način uklanjanja", Choices = choices, DefaultChoice = choices[0].Id,
            Tag = e
        };
    }

    private static Task<List<Entry>> _parts;
    /// <summary>Dijelovi Windowsa i driveri (DISM je spor) čitaju se unaprijed, čim se cleanWe pokrene.</summary>
    public static Task<List<Entry>> Warmup() => _parts ??= SafeTask(ScanWindowsPartsAsync, "Windows parts");

    private static async Task<List<Entry>> SafeTask(Func<Task<List<Entry>>> f, string what)
    {
        try { return await Task.Run(f); } catch (Exception ex) { Log.Error(what, ex); return new(); }
    }

    // ─────────────── Deinstalacija ───────────────

    public async Task ApplyAsync(ItemModel item, ChoiceModel choice, Recorder rec)
    {
        var e = (Entry)item.Tag;
        var mode = choice?.Id ?? item.DefaultChoice;

        if (e.Kind is "capability" or "feature" or "driver" or "provisioned" or "portable")
        {
            await UninstallSpecialAsync(e, rec);
            if (e.Kind == "portable") rec.NotReversible("Mape programa su u Košu za smeće i mogu se vratiti odande.");
            return;
        }

        if (e.NoUninstall)
        {
            rec.Say($"  {e.Name} nema deinstalacijski program — uklanjam ga ručno sa svim ostacima…");
            await DeepCleanAsync(e, rec);
            rec.NotReversible("Program je uklonjen ručno.");
            return;
        }

        if (e.Kind == "cp")
        {
            if (mode == "clean") Leftovers.KillFrom(new[] { e.InstallLocation }.Where(x => !string.IsNullOrEmpty(x)), rec);
            await UninstallViaControlPanelAsync(e, rec);
            var still = await InControlPanelAsync(e.Name);
            if (still && mode != "clean") throw new Exception($"{e.Name} je i dalje na popisu Upravljačke ploče. Deinstalacija je možda otkazana.");
            rec.Say(still ? "  ⚠ Program je i dalje na popisu — čistim ostatke." : $"  ✓ {e.Name} je uklonjen.");
            if (mode == "clean") await DeepCleanAsync(e, rec);
            rec.NotReversible($"{e.Name} je deinstaliran.");
            return;
        }

        if (e.Store)
        {
            rec.Say($"  Uklanjam aplikaciju iz Storea: {e.Name}");
            var r = await Proc.PowerShellAsync($"Remove-AppxPackage -Package {Proc.Quote(e.Package)}{(e.AllUsers ? " -AllUsers" : "")} -ErrorAction Stop; 'OK'", 600, l => rec.Say("    " + l));
            var gone = !(await Proc.PowerShellAsync($"if (Get-AppxPackage{(e.AllUsers ? " -AllUsers" : "")} -Name {Proc.Quote(e.Package.Split('_')[0])} -ErrorAction SilentlyContinue) {{ 'YES' }}", 60)).Output.Contains("YES");
            if (!gone) throw new Exception($"{e.Name} nije uklonjen: {r.Output.Trim()}");
            rec.Say($"  ✓ {e.Name} je uklonjen.");
            if (mode == "clean") await DeepCleanAsync(e, rec);
            rec.NotReversible($"{e.Name} se može ponovno instalirati iz Microsoft Storea.");
            return;
        }

        if (mode == "clean") Leftovers.KillFrom(new[] { e.InstallLocation }.Where(x => !string.IsNullOrEmpty(x)), rec);
        var (file, args) = BuildCommand(e, mode == "normal" ? "normal" : "silent");
        rec.Say($"  Pokrećem: {file} {args}");
        await RunAndWaitAsync(file, args, e, rec);

        if (StillInstalled(e))
        {
            if (mode == "clean")
            {
                rec.Say("  ⚠ Deinstalacijski program nije uklonio program. Uklanjam sve ručno…");
                await DeepCleanAsync(e, rec);
            }
            else
                throw new Exception($"{e.Name} je i dalje instaliran. Deinstalacija je možda otkazana ili traži ponovno pokretanje računala. Pokušajte opciju „Otvori deinstalacijski program” ili „Deinstaliraj i očisti ostatke”.");
        }
        else
        {
            rec.Say($"  ✓ {e.Name} je uklonjen s popisa instaliranih programa.");
            if (mode == "clean") await DeepCleanAsync(e, rec);
        }
        rec.NotReversible($"{e.Name} je deinstaliran. Vraća se ponovnom instalacijom programa.");
    }

    private static (string file, string args) BuildCommand(Entry e, string mode)
    {
        if (e.Msi && e.MsiCode != null)
            return ("msiexec.exe", mode == "silent" ? $"/x {e.MsiCode} /qn /norestart" : $"/x {e.MsiCode}");

        if (mode == "silent" && !string.IsNullOrEmpty(e.Quiet)) return Split(e.Quiet);

        var (file, args) = Split(e.Uninstall ?? e.Quiet);
        if (mode == "silent")
        {
            if (e.Installer == "Inno Setup" && !args.Contains("/VERYSILENT", StringComparison.OrdinalIgnoreCase)) args = (args + " /VERYSILENT /SUPPRESSMSGBOXES /NORESTART").Trim();
            else if (e.Installer == "NSIS" && !Regex.IsMatch(args, @"(^|\s)/S(\s|$)")) args = (args + " /S").Trim();
        }
        return (file, args);
    }

    private static (string, string) Split(string cmd)
    {
        cmd = Environment.ExpandEnvironmentVariables((cmd ?? "").Trim());
        if (cmd.StartsWith('"'))
        {
            var end = cmd.IndexOf('"', 1);
            if (end > 0) return (cmd[1..end], cmd[(end + 1)..].Trim());
        }
        var m = Regex.Match(cmd, @"^(.+?\.exe)(\s+.*)?$", RegexOptions.IgnoreCase);
        if (m.Success) return (m.Groups[1].Value, m.Groups[2].Value.Trim());
        var sp = cmd.IndexOf(' ');
        return sp > 0 ? (cmd[..sp], cmd[(sp + 1)..]) : (cmd, "");
    }

    private static readonly string[] HelperNames = { "au_", "un_a", "un_b", "uninst", "unins", "uninstall", "_iu14d2n", "uninstaller" };

    /// <summary>Pokreće deinstalacijski program s vidljivim prozorom i čeka da on (i njegove kopije u Tempu) završe.</summary>
    private static async Task RunAndWaitAsync(string file, string args, Entry e, Recorder rec)
    {
        Process p;
        try
        {
            p = Process.Start(new ProcessStartInfo(file, args) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(file) is { Length: > 0 } d && Directory.Exists(d) ? d : Environment.SystemDirectory });
        }
        catch (Exception ex) { throw new Exception($"Deinstalacijski program se ne može pokrenuti ({file}): {ex.Message}"); }
        if (p == null) return;
        var sw = Stopwatch.StartNew();
        await p.WaitForExitAsync();
        rec.Say($"  Deinstalacijski program je završio (kod {SafeExit(p)}). Provjeravam…");

        // Mnogi deinstalacijski programi kopiraju se u Temp i odmah završe; čekamo dok traju njihove kopije ili dok unos ne nestane.
        var limit = TimeSpan.FromMinutes(20);
        var lastSay = DateTime.MinValue;
        while (sw.Elapsed < limit && StillInstalled(e))
        {
            var helpers = Process.GetProcesses().Where(x =>
            {
                try { var n = x.ProcessName.ToLowerInvariant(); return HelperNames.Any(h => n.StartsWith(h)); } catch { return false; }
            }).ToList();
            if (helpers.Count == 0 && sw.Elapsed > TimeSpan.FromSeconds(8)) break;
            if ((DateTime.Now - lastSay).TotalSeconds > 15 && helpers.Count > 0)
            {
                rec.Say($"  Čekam da deinstalacija završi ({string.Join(", ", helpers.Select(h => h.ProcessName).Distinct())})… Ako se otvorio prozor deinstalacije, dovršite ga.");
                lastSay = DateTime.Now;
            }
            await Task.Delay(1500);
        }
    }

    private static string SafeExit(Process p) { try { return p.ExitCode.ToString(); } catch { return "?"; } }

    private static bool StillInstalled(Entry e)
    {
        if (e.KeyPath == null) return e.MsiCode != null && MsiInstalled(e.MsiCode);
        try { using var k = Reg.Open(e.KeyPath); return k != null; } catch { return false; }
    }

    /// <summary>Dubinsko traženje i brisanje svih ostataka programa.</summary>
    private static async Task DeepCleanAsync(Entry e, Recorder rec)
    {
        rec.Say("  Tražim ostatke programa (Program Files, ProgramData, AppData, Temp, registar, servisi, zadaci, pokretanje, vatrozid)…");
        var list = await Leftovers.FindAsync(e, _all);
        if (list.Count == 0) rec.Say("  Nisu pronađeni ostaci u mapama ni u registru.");
        else
        {
            rec.Say($"  Pronađeno ostataka: {list.Count}");
            foreach (var l in list)
                rec.Say($"    • {l.Detail}: {l.Path}{(l.Name != null && l.Kind is "runvalue" or "task" ? " → " + l.Name : "")}{(l.Size > 0 ? " (" + Text.Size(l.Size) + ")" : "")}");
            await Leftovers.DeleteAsync(list, e.InstallLocation, rec);
        }
        CleanLeftovers(e, rec);
        var total = list.Where(l => l.Kind == "folder").Sum(l => l.Size);
        rec.Say($"  ✓ Čišćenje gotovo{(total > 0 ? $", oslobođeno {Text.Size(total)}" : "")}.");
    }

    /// <summary>Briše preostalu mapu programa, unos u registru i prečace u Start izborniku i na radnoj površini.</summary>
    private static void CleanLeftovers(Entry e, Recorder rec)
    {
        // 1) Mapa programa (samo ako je sigurno: ne korijen diska, ne Windows, ne Program Files sam po sebi)
        var dir = e.InstallLocation;
        if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir) && IsSafeToDelete(dir))
        {
            try { Directory.Delete(dir, true); rec.Say($"  ✓ Obrisana mapa: {dir}"); }
            catch (Exception ex) { rec.Say($"  ⚠ Mapa nije potpuno obrisana ({ex.Message}). Ostatak će se obrisati nakon ponovnog pokretanja."); ScheduleDelete(dir); }
        }

        // 2) Unos u registru
        if (e.KeyPath != null && StillInstalled(e))
        {
            try
            {
                var (hive, sub) = Reg.Split(e.KeyPath);
                foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
                {
                    using var root = RegistryKey.OpenBaseKey(hive, view);
                    root.DeleteSubKeyTree(sub, false);
                }
                rec.Say("  ✓ Uklonjen unos s popisa instaliranih programa");
            }
            catch (Exception ex) { rec.Say("  ⚠ Unos u registru nije uklonjen: " + ex.Message); }
        }

        // 3) Prečaci koji pokazuju na obrisanu mapu ili nose ime programa
        var folders = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu),
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory)
        };
        var key = Regex.Replace(e.Name, @"\s*\(.*?\)|\s+[\d.]+$", "").Trim();
        foreach (var f in folders.Where(Directory.Exists))
        {
            IEnumerable<string> links;
            try { links = Directory.EnumerateFiles(f, "*.lnk", SearchOption.AllDirectories).ToList(); } catch { continue; }
            foreach (var lnk in links)
            {
                var target = StartupProvider.ShortcutTargetPublic(lnk);
                var byDir = !string.IsNullOrEmpty(dir) && target != null && target.StartsWith(dir, StringComparison.OrdinalIgnoreCase);
                var byName = key.Length >= 3 && Path.GetFileNameWithoutExtension(lnk).StartsWith(key, StringComparison.OrdinalIgnoreCase) && (target == null || !File.Exists(target));
                if (byDir || byName)
                {
                    try { File.Delete(lnk); rec.Say("  ✓ Obrisan prečac: " + Path.GetFileName(lnk)); } catch { }
                }
            }
            // prazne mape u Start izborniku
            try
            {
                foreach (var d in Directory.EnumerateDirectories(f, "*", SearchOption.AllDirectories).OrderByDescending(x => x.Length))
                    if (!Directory.EnumerateFileSystemEntries(d).Any() && Path.GetFileName(d).StartsWith(key.Split(' ')[0], StringComparison.OrdinalIgnoreCase)) Directory.Delete(d);
            }
            catch { }
        }
    }

    private static bool IsSafeToDelete(string dir)
    {
        try
        {
            var full = Path.GetFullPath(dir).TrimEnd('\\');
            var forbidden = new[]
            {
                Path.GetPathRoot(full)?.TrimEnd('\\'),
                Environment.GetFolderPath(Environment.SpecialFolder.Windows), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), Environment.GetFolderPath(Environment.SpecialFolder.Desktop)
            }.Where(x => !string.IsNullOrEmpty(x)).Select(x => x.TrimEnd('\\'));
            if (forbidden.Any(x => string.Equals(x, full, StringComparison.OrdinalIgnoreCase))) return false;
            if (full.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows), StringComparison.OrdinalIgnoreCase)) return false;
            return full.Count(c => c == '\\') >= 2; // barem dvije razine ispod korijena diska
        }
        catch { return false; }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern bool MoveFileEx(string existing, string newName, int flags);

    private static void ScheduleDelete(string dir)
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)) MoveFileEx(f, null, 4); // MOVEFILE_DELAY_UNTIL_REBOOT
            foreach (var d in Directory.EnumerateDirectories(dir, "*", SearchOption.AllDirectories).OrderByDescending(x => x.Length)) MoveFileEx(d, null, 4);
            MoveFileEx(dir, null, 4);
        }
        catch { }
    }
}
