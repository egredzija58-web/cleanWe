using System.Diagnostics;
using CleanWe.Core;
using Microsoft.Win32;

namespace CleanWe.Providers;

public sealed class AppDef
{
    public string Id { get; set; }
    public string Title { get; set; }
    public string Badge { get; set; }
    public string What { get; set; }
    public bool Rec { get; set; }
}

/// <summary>Instalacija programa preko wingeta.</summary>
public sealed class InstallProvider : ICategoryProvider
{
    public string Id => "apps";
    public string Name => "Instalacija programa";
    public string Group => "Programi";
    public string Icon => "M12 3v12M7 10l5 5 5-5M4 19h16";
    public string Description => "Označite programe koje želite. Instaliraju se automatski preko wingeta, uvijek u najnovijoj verziji.";

    public Task<List<ItemModel>> LoadAsync()
    {
        var apps = Json.Embedded<List<AppDef>>("apps.json");
        return Task.FromResult(apps.Select(a => new ItemModel
        {
            Id = "app:" + a.Id, Title = a.Title, Sub = a.Id, Mono = true, Badge = a.Badge, Tone = "info", Rec = a.Rec, What = a.What,
            Facts = new() { new[] { "Izvor", "winget (Microsoftov upravitelj paketa)" }, new[] { "Može se vratiti", "Da, deinstalacijom" } },
            Tech = new() { $"winget install -e --id {a.Id}" }, Tag = a
        }).ToList());
    }

    public async Task ApplyAsync(ItemModel item, ChoiceModel choice, Recorder rec)
    {
        var a = (AppDef)item.Tag;
        var r = await Proc.CmdAsync($"winget install -e --id {a.Id} --silent --accept-package-agreements --accept-source-agreements --disable-interactivity", 3600, l => { if (!string.IsNullOrWhiteSpace(l) && l.Trim().Length > 2) rec.Say("    " + l.Trim()); });
        if (r.ExitCode == -1) throw new Exception("winget nije pronađen. Instalirajte „App Installer” iz Microsoft Storea.");
        rec.UndoCommand($"winget uninstall -e --id {a.Id} --silent --accept-source-agreements --disable-interactivity");
    }
}

/// <summary>Deinstalacija instaliranih programa.</summary>
public sealed class UninstallProvider : ICategoryProvider
{
    public string Id => "uninstall";
    public string Name => "Uninstall";
    public string Group => "Čišćenje";
    public string Icon => "M4 4h16v16H4zM8 12h8";
    public string Description => "Programi instalirani na ovom računalu. Označite one koje želite ukloniti. Programi se uklanjaju njihovim vlastitim deinstalacijskim programom.";

    private sealed class Entry
    {
        public string Name, Publisher, Version, Uninstall, Quiet, Key;
        public long Size;
        public DateTime? Installed;
        public bool Msi;
    }

    private static readonly string[] Bloat = { "mcafee", "norton", "wildtangent", "booking.com", "candy crush", "dropbox promotion", "expressvpn", "avast", "avg ", "wps office" };

    public Task<List<ItemModel>> LoadAsync() => Task.Run(() =>
    {
        var list = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        void Scan(RegistryKey root, string path)
        {
            using var k = root.OpenSubKey(path);
            if (k == null) return;
            foreach (var sub in k.GetSubKeyNames())
            {
                try
                {
                    using var e = k.OpenSubKey(sub);
                    var name = e?.GetValue("DisplayName") as string;
                    var un = e?.GetValue("UninstallString") as string;
                    if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(un)) continue;
                    if (e.GetValue("SystemComponent") is int sc && sc == 1) continue;
                    if (e.GetValue("ParentKeyName") != null || e.GetValue("ReleaseType") != null) continue;
                    DateTime? inst = null;
                    if (e.GetValue("InstallDate") is string d && DateTime.TryParseExact(d, "yyyyMMdd", null, System.Globalization.DateTimeStyles.None, out var dt)) inst = dt;
                    list[name] = new Entry
                    {
                        Name = name, Publisher = e.GetValue("Publisher") as string, Version = e.GetValue("DisplayVersion") as string,
                        Uninstall = un, Quiet = e.GetValue("QuietUninstallString") as string, Key = sub,
                        Size = (e.GetValue("EstimatedSize") is int kb ? kb : 0) * 1024L, Installed = inst,
                        Msi = e.GetValue("WindowsInstaller") is int wi && wi == 1
                    };
                }
                catch { }
            }
        }
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            using var lm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            Scan(lm, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
        }
        using (var cu = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64))
            Scan(cu, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");

        return list.Values.OrderBy(e => e.Name).Select(e =>
        {
            var bloat = Bloat.Any(b => e.Name.ToLowerInvariant().Contains(b));
            var risky = e.Name.Contains("Microsoft Edge", StringComparison.OrdinalIgnoreCase) || e.Name.Contains("Visual C++", StringComparison.OrdinalIgnoreCase) || e.Name.Contains(".NET", StringComparison.OrdinalIgnoreCase);
            var sub = string.Join(" · ", new[] { Text.Size(e.Size), e.Publisher }.Where(s => !string.IsNullOrEmpty(s)));
            return new ItemModel
            {
                Id = "un:" + e.Key, Title = e.Name, Sub = string.IsNullOrEmpty(sub) ? e.Version : sub,
                Badge = bloat ? "Preporučeno" : risky ? "Oprez" : "", Tone = bloat ? "ok" : "warn", Rec = bloat,
                What = risky
                    ? "Ovaj paket koriste drugi programi ili Windows. Uklanjanje može uzrokovati da neki programi prestanu raditi. Preporučujemo ga ostaviti ako niste sigurni."
                    : bloat ? "Ovaj program obično dolazi predinstaliran ili kao probna verzija. Sigurno ga je ukloniti."
                    : "Uklanja program njegovim vlastitim deinstalacijskim programom. Ako program ne podržava tiho uklanjanje, otvorit će se njegov prozor za deinstalaciju.",
                Facts = new()
                {
                    new[] { "Verzija", e.Version ?? "—" },
                    new[] { "Izdavač", e.Publisher ?? "—" },
                    new[] { "Veličina", string.IsNullOrEmpty(Text.Size(e.Size)) ? "—" : Text.Size(e.Size) },
                    new[] { "Instalirano", e.Installed.HasValue ? Text.Date(e.Installed.Value) : "—" },
                    new[] { "Može se vratiti", "Ne (ponovnom instalacijom)" }
                },
                Tech = new() { e.Quiet ?? e.Uninstall }, Tag = e
            };
        }).ToList();
    });

    public async Task ApplyAsync(ItemModel item, ChoiceModel choice, Recorder rec)
    {
        var e = (Entry)item.Tag;
        string cmd;
        if (e.Msi && System.Text.RegularExpressions.Regex.Match(e.Uninstall, @"\{[0-9A-Fa-f\-]{36}\}") is { Success: true } g)
            cmd = $"msiexec /x {g.Value} /qb /norestart";
        else cmd = e.Quiet ?? e.Uninstall;
        rec.Say("  " + cmd);
        await Proc.CmdAsync(cmd, 3600);
        rec.NotReversible($"{e.Name} je deinstaliran. Vraća se ponovnom instalacijom programa.");
    }
}

/// <summary>Programi koji se pokreću s Windowsom.</summary>
public sealed class StartupProvider : ICategoryProvider
{
    public string Id => "startup";
    public string Name => "Pokretanje";
    public string Group => "Čišćenje";
    public string Icon => "M12 3v9M6.3 6.3a8 8 0 1 0 11.4 0";
    public string Description => "Programi koji se sami pokreću s Windowsom, iz registra i mape Startup. Za svaki odaberite hoće li se isključiti, odgoditi ili potpuno ukloniti iz pokretanja.";

    private sealed class Entry
    {
        public string Name, Command, Source, RunKey, ApprovedKey, FilePath, Exe;
        public bool Enabled, Broken;
    }

    private static readonly List<ChoiceModel> Actions = new()
    {
        new() { Id = "disable", Label = "Isključi", Sub = "Program ostaje instaliran, samo se ne pokreće sam. Ponovno se uključuje jednim klikom ili poništavanjem sesije." },
        new() { Id = "delay", Label = "Odgodi 60 sekundi", Sub = "Pokreće se minutu nakon prijave, kad se sustav već učitao." },
        new() { Id = "remove", Label = "Ukloni iz pokretanja", Sub = "Briše unos iz registra ili mape Startup. cleanWe prije brisanja sprema kopiju, pa se može vratiti poništavanjem sesije.", Badge = "Trajno", Tone = "warn" },
        new() { Id = "enable", Label = "Uključi", Sub = "Ponovno uključuje program koji je isključen." }
    };

    public Task<List<ItemModel>> LoadAsync() => Task.Run(() =>
    {
        var entries = new List<Entry>();
        void FromRun(RegistryHive hive, RegistryView view, string runPath, string approvedPath, string src)
        {
            using var root = RegistryKey.OpenBaseKey(hive, view);
            using var k = root.OpenSubKey(runPath);
            if (k == null) return;
            foreach (var n in k.GetValueNames())
            {
                var cmd = k.GetValue(n) as string;
                if (string.IsNullOrWhiteSpace(cmd)) continue;
                var exe = ExtractExe(cmd);
                entries.Add(new Entry
                {
                    Name = n, Command = cmd, Source = src, Exe = exe,
                    RunKey = Reg.Join(hive, runPath), ApprovedKey = Reg.Join(hive, approvedPath),
                    Enabled = IsApproved(Reg.Join(hive, approvedPath), n),
                    Broken = exe != null && !File.Exists(exe)
                });
            }
        }
        const string run = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
        const string appr = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
        FromRun(RegistryHive.CurrentUser, RegistryView.Registry64, run, appr, "Registar (korisnik)");
        FromRun(RegistryHive.LocalMachine, RegistryView.Registry64, run, appr, "Registar (svi korisnici)");
        FromRun(RegistryHive.LocalMachine, RegistryView.Registry32, run, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run32", "Registar (32-bitni)");

        void FromFolder(string folder, RegistryHive hive, string src)
        {
            if (!Directory.Exists(folder)) return;
            foreach (var f in Directory.GetFiles(folder).Where(f => !f.EndsWith("desktop.ini", StringComparison.OrdinalIgnoreCase)))
            {
                var name = Path.GetFileName(f);
                var target = f.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ? ShortcutTarget(f) : f;
                var ap = Reg.Join(hive, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\StartupFolder");
                entries.Add(new Entry
                {
                    Name = Path.GetFileNameWithoutExtension(f), Command = target ?? f, Source = src, FilePath = f, Exe = target,
                    ApprovedKey = ap, Enabled = IsApproved(ap, name), Broken = target != null && !File.Exists(target)
                });
            }
        }
        FromFolder(Environment.GetFolderPath(Environment.SpecialFolder.Startup), RegistryHive.CurrentUser, "Mapa Startup (korisnik)");
        FromFolder(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), RegistryHive.LocalMachine, "Mapa Startup (svi korisnici)");

        // Odgođeni programi (cleanWe zadaci)
        return entries.Select(e =>
        {
            string company = null;
            try { if (e.Exe != null && File.Exists(e.Exe)) company = FileVersionInfo.GetVersionInfo(e.Exe).CompanyName; } catch { }
            var keep = (company ?? "").Contains("Realtek", StringComparison.OrdinalIgnoreCase) || (e.Name ?? "").Contains("SecurityHealth", StringComparison.OrdinalIgnoreCase);
            var badge = e.Broken ? "Pokvaren unos" : !e.Enabled ? "Isključeno" : keep ? "Ostavite" : "Uključeno";
            var tone = e.Broken ? "bad" : !e.Enabled ? "info" : keep ? "info" : "warn";
            return new ItemModel
            {
                Id = "st:" + e.Source + ":" + e.Name, Title = e.Name, Sub = $"{e.Source}{(company != null ? " · " + company : "")}",
                Badge = badge, Tone = tone, Rec = e.Broken,
                What = e.Broken
                    ? "Unos pokazuje na program koji više ne postoji na računalu. Windows pri svakom pokretanju pokušava otvoriti nepostojeću datoteku. Sigurno ga je ukloniti."
                    : keep ? "Ovaj program je dio drivera ili sigurnosti sustava. Preporučujemo ga ostaviti uključenim ili samo odgoditi."
                    : "Program se pokreće automatski pri prijavi u Windows. Ako ga ne trebate odmah, isključite ga ili odgodite: sustav će se brže pokretati i imat ćete više slobodnog RAM-a.",
                Facts = new() { new[] { "Zapisano u", e.Source }, new[] { "Stanje", e.Enabled ? "Uključeno" : "Isključeno" }, new[] { "Izdavač", company ?? "—" } },
                Tech = new() { e.Command, e.RunKey ?? e.FilePath ?? "" },
                ChoiceLabel = "Što napraviti",
                Choices = Actions.Where(a => e.Enabled ? a.Id != "enable" : a.Id is "enable" or "remove").ToList(),
                DefaultChoice = e.Broken ? "remove" : e.Enabled ? (keep ? "delay" : "disable") : "enable",
                Tag = e
            };
        }).OrderBy(i => i.Title).ToList();
    });

    public async Task ApplyAsync(ItemModel item, ChoiceModel choice, Recorder rec)
    {
        var e = (Entry)item.Tag;
        var act = choice?.Id ?? item.DefaultChoice;
        var valueName = e.FilePath != null ? Path.GetFileName(e.FilePath) : e.Name;
        switch (act)
        {
            case "disable":
            case "enable":
            {
                // StartupApproved: 12 bajtova, prvi bajt 02 = uključeno, 03 = isključeno (+ FILETIME).
                var data = new byte[12];
                data[0] = act == "disable" ? (byte)3 : (byte)2;
                BitConverter.GetBytes(DateTime.Now.ToFileTime()).CopyTo(data, 4);
                rec.SetValue(e.ApprovedKey, valueName, RegistryValueKind.Binary, data);
                rec.Say($"  {e.Name}: {(act == "disable" ? "isključeno" : "uključeno")}");
                break;
            }
            case "remove":
                await RemoveAsync(e, rec);
                break;
            case "delay":
            {
                var task = $"cleanWe\\Odgođeno\\{Paths.Safe(e.Name)}";
                string file, args;
                if (e.FilePath != null)
                {
                    // Prečac iz mape Startup kopiramo u cleanWe i pokrećemo ga preko Explorera.
                    var dir = Path.Combine(Paths.Data, "Delayed");
                    Directory.CreateDirectory(dir);
                    var copy = Path.Combine(dir, Path.GetFileName(e.FilePath));
                    File.Copy(e.FilePath, copy, true);
                    file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
                    args = $"\"{copy}\"";
                }
                else (file, args) = SplitCommand(Environment.ExpandEnvironmentVariables(e.Command));
                var xml = $@"<?xml version=""1.0"" encoding=""UTF-16""?>
<Task version=""1.2"" xmlns=""http://schemas.microsoft.com/windows/2004/02/mit/task"">
  <Triggers><LogonTrigger><Enabled>true</Enabled><Delay>PT60S</Delay><UserId>{System.Security.SecurityElement.Escape(Environment.UserDomainName + "\\" + Environment.UserName)}</UserId></LogonTrigger></Triggers>
  <Principals><Principal id=""Author""><UserId>{System.Security.SecurityElement.Escape(Environment.UserDomainName + "\\" + Environment.UserName)}</UserId><LogonType>InteractiveToken</LogonType><RunLevel>LeastPrivilege</RunLevel></Principal></Principals>
  <Settings><MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy><DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries><StopIfGoingOnBatteries>false</StopIfGoingOnBatteries><ExecutionTimeLimit>PT0S</ExecutionTimeLimit></Settings>
  <Actions Context=""Author""><Exec><Command>{System.Security.SecurityElement.Escape(file)}</Command><Arguments>{System.Security.SecurityElement.Escape(args)}</Arguments></Exec></Actions>
</Task>";
                var xf = Path.Combine(Paths.Data, "delay-task.xml");
                File.WriteAllText(xf, xml, System.Text.Encoding.Unicode);
                var r = await Proc.CmdAsync($"schtasks /Create /TN \"{task}\" /XML \"{xf}\" /F", 60);
                if (!r.Ok) throw new Exception("Zakazani zadatak nije stvoren: " + r.Output.Trim());
                rec.UndoCommand($"schtasks /Delete /TN \"{task}\" /F");
                await RemoveAsync(e, rec);
                rec.Say($"  {e.Name}: pokreće se 60 sekundi nakon prijave");
                break;
            }
        }
    }

    private static async Task RemoveAsync(Entry e, Recorder rec)
    {
        if (e.FilePath != null)
        {
            var backup = Path.Combine(Paths.Backups, "Startup", DateTime.Now.ToString("yyyyMMdd-HHmmss"));
            Directory.CreateDirectory(backup);
            var dest = Path.Combine(backup, Path.GetFileName(e.FilePath));
            File.Move(e.FilePath, dest, true);
            rec.UndoCommand($"move /y \"{dest}\" \"{e.FilePath}\"");
        }
        else
        {
            rec.DeleteValue(e.RunKey, e.Name);
        }
        await Task.CompletedTask;
        rec.Say($"  {e.Name}: uklonjeno iz pokretanja (kopija je spremljena)");
    }

    private static bool IsApproved(string key, string name)
    {
        if (Reg.Get(key, name) is byte[] b && b.Length > 0) return b[0] % 2 == 0; // 02/06 = uključeno, 03/07 = isključeno
        return true;
    }

    public static string ExtractExe(string cmd)
    {
        if (string.IsNullOrWhiteSpace(cmd)) return null;
        cmd = Environment.ExpandEnvironmentVariables(cmd.Trim());
        if (cmd.StartsWith('"'))
        {
            var end = cmd.IndexOf('"', 1);
            return end > 1 ? cmd[1..end] : null;
        }
        var idx = cmd.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        if (idx > 0) return cmd[..(idx + 4)];
        var sp = cmd.IndexOf(' ');
        return sp > 0 ? cmd[..sp] : cmd;
    }

    private static (string, string) SplitCommand(string cmd)
    {
        cmd = cmd.Trim();
        if (cmd.StartsWith('"'))
        {
            var end = cmd.IndexOf('"', 1);
            return (cmd[1..end], cmd[(end + 1)..].Trim());
        }
        var idx = cmd.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        if (idx > 0) return (cmd[..(idx + 4)], cmd[(idx + 4)..].Trim());
        var sp = cmd.IndexOf(' ');
        return sp > 0 ? (cmd[..sp], cmd[(sp + 1)..]) : (cmd, "");
    }

    private static string ShortcutTarget(string lnk)
    {
        try
        {
            var type = Type.GetTypeFromProgID("WScript.Shell");
            dynamic shell = Activator.CreateInstance(type);
            dynamic sc = shell.CreateShortcut(lnk);
            string t = sc.TargetPath;
            return string.IsNullOrEmpty(t) ? null : t;
        }
        catch { return null; }
    }
}

/// <summary>Način rada (GPU, štednja energije, prioritet) za pojedine programe.</summary>
public sealed class AppPowerProvider : ICategoryProvider
{
    public string Id => "apppower";
    public string Name => "Snaga po programu";
    public string Group => "Programi";
    public string Icon => "M5 18h14M7 18V9M12 18V5M17 18v-6";
    public string Description => "Svakom programu ili igri dodijelite način rada. Windows tada tom programu daje snažniju grafičku karticu, ne usporava ga zbog štednje energije i daje mu prednost na procesoru. Programe dodajete tipkom „Dodaj program…”.";

    private const string GpuKey = @"HKCU\Software\Microsoft\DirectX\UserGpuPreferences";
    private const string Ifeo = @"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options";

    private static readonly List<ChoiceModel> Modes = new()
    {
        new() { Id = "eco", Label = "Štedljivo", Sub = "Integrirana grafika, Windows smije štedjeti energiju." },
        new() { Id = "std", Label = "Standardno", Sub = "Windows sam odlučuje." },
        new() { Id = "high", Label = "Visoke performanse", Sub = "Snažnija grafička kartica i bez usporavanja zbog štednje energije." },
        new() { Id = "max", Label = "Maksimalno", Sub = "Kao Visoke performanse, uz visoki prioritet na procesoru.", Badge = "Za igre", Tone = "ok" }
    };

    public Task<List<ItemModel>> LoadAsync() => Task.Run(() =>
    {
        var paths = new HashSet<string>(AppSettings.Current.AppPowerPaths, StringComparer.OrdinalIgnoreCase);
        try
        {
            using var k = Reg.Open(GpuKey);
            if (k != null) foreach (var n in k.GetValueNames()) if (n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) paths.Add(n);
        }
        catch { }
        return paths.Where(File.Exists).Select(p =>
        {
            var mode = CurrentMode(p);
            var label = Modes.First(m => m.Id == mode).Label;
            string title;
            try { title = FileVersionInfo.GetVersionInfo(p).FileDescription; } catch { title = null; }
            if (string.IsNullOrWhiteSpace(title)) title = Path.GetFileNameWithoutExtension(p);
            return new ItemModel
            {
                Id = "pw:" + p, Title = title, Sub = p, Badge = label, Tone = mode is "high" or "max" ? "ok" : "info",
                What = $"Program trenutno radi u načinu „{label}”. Odaberite novi način i kliknite Primijeni.",
                Facts = new() { new[] { "Trenutno", label }, new[] { "Datoteka", Path.GetFileName(p) } },
                Tech = new() { GpuKey, "GpuPreference=2;", $"powercfg /powerthrottling disable /path \"{p}\"", $"IFEO\\{Path.GetFileName(p)}\\PerfOptions  CpuPriorityClass = 3" },
                ChoiceLabel = "Način rada", Choices = Modes, DefaultChoice = mode is "std" or "eco" ? "high" : mode, Tag = p
            };
        }).OrderBy(i => i.Title).ToList();
    });

    private static string CurrentMode(string path)
    {
        var gpu = Reg.Get(GpuKey, path) as string ?? "";
        var prio = Reg.Get($@"{Ifeo}\{Path.GetFileName(path)}\PerfOptions", "CpuPriorityClass");
        if (gpu.Contains("GpuPreference=2") && prio is int p && p == 3) return "max";
        if (gpu.Contains("GpuPreference=2")) return "high";
        if (gpu.Contains("GpuPreference=1")) return "eco";
        return "std";
    }

    public static void AddProgram(string path)
    {
        if (!AppSettings.Current.AppPowerPaths.Contains(path, StringComparer.OrdinalIgnoreCase))
        {
            AppSettings.Current.AppPowerPaths.Add(path);
            AppSettings.Save();
        }
    }

    public async Task ApplyAsync(ItemModel item, ChoiceModel choice, Recorder rec)
    {
        var path = (string)item.Tag;
        var mode = choice?.Id ?? item.DefaultChoice;
        var exe = Path.GetFileName(path);
        var perf = $@"{Ifeo}\{exe}\PerfOptions";

        switch (mode)
        {
            case "eco": rec.SetValue(GpuKey, path, RegistryValueKind.String, "GpuPreference=1;"); break;
            case "std": rec.DeleteValue(GpuKey, path); break;
            default: rec.SetValue(GpuKey, path, RegistryValueKind.String, "GpuPreference=2;"); break;
        }

        if (mode is "high" or "max")
        {
            await Proc.CmdAsync($"powercfg /powerthrottling disable /path \"{path}\"", 30);
            rec.UndoCommand($"powercfg /powerthrottling reset /path \"{path}\"");
        }
        else
        {
            await Proc.CmdAsync($"powercfg /powerthrottling reset /path \"{path}\"", 30);
        }

        if (mode == "max") rec.SetValue(perf, "CpuPriorityClass", RegistryValueKind.DWord, 3);
        else rec.DeleteValue(perf, "CpuPriorityClass");

        rec.Say($"  {item.Title} → {Modes.First(m => m.Id == mode).Label}");
        AddProgram(path);
    }
}
