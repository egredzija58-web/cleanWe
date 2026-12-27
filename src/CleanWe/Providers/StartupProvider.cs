using System.Diagnostics;
using CleanWe.Core;
using Microsoft.Win32;

namespace CleanWe.Providers;

/// <summary>
/// Sve što se pokreće s Windowsom (kao Upravitelj zadataka i više):
/// ključevi Run/RunOnce, mape Startup, aplikacije iz Storea, zakazani zadaci pri prijavi/pokretanju i servisi drugih proizvođača.
/// </summary>
public sealed class StartupProvider : ICategoryProvider
{
    public string Id => "startup";
    public string Name => "Pokretanje";
    public string Group => "Čišćenje";
    public string Icon => "M12 3v9M6.3 6.3a8 8 0 1 0 11.4 0";
    public string Description => "Sve što se pokreće s Windowsom: programi iz registra i mape Startup, aplikacije iz Microsoft Storea, zakazani zadaci pri prijavi i servisi drugih proizvođača. Za svaku stavku desno odaberite hoće li se isključiti, odgoditi ili ukloniti.";

    private const char Sep = '¦';

    public sealed class Entry
    {
        public string Kind;            // run, runonce, folder, store, task, service
        public string Name, Command, Exe, Source, Trigger = "Pri prijavi";
        public string RunKey, ApprovedKey, ValueName, FilePath;  // registar / mapa
        public string StoreKey;                                   // Store: ključ s vrijednošću State
        public string TaskPath, TaskName;                          // zakazani zadatak
        public string Service;                                     // servis
        public bool Enabled, Broken, Delayed;
        public string Company, Product;
    }

    // ─────────────── Popis ───────────────

    public async Task<List<ItemModel>> LoadAsync()
    {
        var entries = await Task.Run(ScanLocal);
        try { entries.AddRange(await ScanPowerShellAsync()); } catch (Exception ex) { Log.Error("Startup PS", ex); }
        await Task.Run(() =>
        {
            foreach (var e in entries)
            {
                try
                {
                    if (e.Exe != null && File.Exists(e.Exe))
                    {
                        var vi = FileVersionInfo.GetVersionInfo(e.Exe);
                        e.Company = string.IsNullOrWhiteSpace(vi.CompanyName) ? null : vi.CompanyName.Trim();
                        e.Product = string.IsNullOrWhiteSpace(vi.FileDescription) ? null : vi.FileDescription.Trim();
                    }
                }
                catch { }
            }
        });
        return entries.Select(ToItem).OrderBy(i => i.Status == "Aktivno" ? 0 : 1).ThenBy(i => i.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    private static List<Entry> ScanLocal()
    {
        var list = new List<Entry>();
        const string run = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
        const string runOnce = @"SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnce";
        const string appr = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";

        void FromRun(RegistryHive hive, RegistryView view, string key, string approved, string src, string kind)
        {
            using var root = RegistryKey.OpenBaseKey(hive, view);
            using var k = root.OpenSubKey(key);
            if (k == null) return;
            foreach (var n in k.GetValueNames())
            {
                if (string.IsNullOrEmpty(n)) continue;
                var cmd = k.GetValue(n) as string;
                if (string.IsNullOrWhiteSpace(cmd)) continue;
                var exe = ExtractExe(cmd);
                var path = view == RegistryView.Registry32 && hive == RegistryHive.LocalMachine ? key.Replace("SOFTWARE\\", "SOFTWARE\\WOW6432Node\\") : key;
                var approvedKey = approved == null ? null : Reg.Join(hive, approved);
                list.Add(new Entry
                {
                    Kind = kind, Name = n, ValueName = n, Command = cmd, Exe = exe, Source = src,
                    RunKey = Reg.Join(hive, path), ApprovedKey = approvedKey,
                    Enabled = approvedKey == null || IsApproved(approvedKey, n),
                    Broken = exe != null && Path.IsPathRooted(exe) && !File.Exists(exe)
                });
            }
        }
        FromRun(RegistryHive.CurrentUser, RegistryView.Registry64, run, appr + "Run", "Registar · trenutni korisnik", "run");
        FromRun(RegistryHive.LocalMachine, RegistryView.Registry64, run, appr + "Run", "Registar · svi korisnici", "run");
        FromRun(RegistryHive.LocalMachine, RegistryView.Registry32, run, appr + "Run32", "Registar · svi korisnici (32-bitni)", "run");
        FromRun(RegistryHive.CurrentUser, RegistryView.Registry64, runOnce, null, "Registar · jednokratno (RunOnce)", "runonce");
        FromRun(RegistryHive.LocalMachine, RegistryView.Registry64, runOnce, null, "Registar · jednokratno (RunOnce)", "runonce");
        FromRun(RegistryHive.LocalMachine, RegistryView.Registry32, runOnce, null, "Registar · jednokratno (RunOnce, 32-bitni)", "runonce");

        void FromFolder(string folder, RegistryHive hive, string src)
        {
            if (!Directory.Exists(folder)) return;
            foreach (var f in Directory.GetFiles(folder).Where(f => !f.EndsWith("desktop.ini", StringComparison.OrdinalIgnoreCase)))
            {
                var name = Path.GetFileName(f);
                var target = f.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ? ShortcutTargetPublic(f) : f;
                var ap = Reg.Join(hive, appr + "StartupFolder");
                list.Add(new Entry
                {
                    Kind = "folder", Name = Path.GetFileNameWithoutExtension(f), ValueName = name, Command = target ?? f, Source = src, FilePath = f, Exe = target,
                    ApprovedKey = ap, Enabled = IsApproved(ap, name), Broken = target != null && !File.Exists(target)
                });
            }
        }
        FromFolder(Environment.GetFolderPath(Environment.SpecialFolder.Startup), RegistryHive.CurrentUser, "Mapa Startup · trenutni korisnik");
        FromFolder(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), RegistryHive.LocalMachine, "Mapa Startup · svi korisnici");
        return list;
    }

    private const string StoreRoot = @"HKCU\Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\SystemAppData";

    private static async Task<List<Entry>> ScanPowerShellAsync()
    {
        var ps =
            "$names=@{}; Get-StartApps -ErrorAction SilentlyContinue | ForEach-Object { $names[$_.AppID.Split('!')[0]] = $_.Name }; " +
            "$names.GetEnumerator() | ForEach-Object { 'APP¦' + $_.Key + '¦' + $_.Value }; " +
            "Get-ScheduledTask -ErrorAction SilentlyContinue | Where-Object { $_.TaskPath -notlike '\\Microsoft\\*' } | ForEach-Object { " +
            "  $t=$_; $tr=@($t.Triggers | ForEach-Object { $_.CimClass.CimClassName }); " +
            "  if ($tr -contains 'MSFT_TaskLogonTrigger' -or $tr -contains 'MSFT_TaskBootTrigger') { " +
            "    $a=@($t.Actions | Where-Object { $_.Execute })[0]; $kind = if ($tr -contains 'MSFT_TaskBootTrigger') { 'boot' } else { 'logon' }; " +
            "    'TASK¦' + $t.TaskPath + '¦' + $t.TaskName + '¦' + $t.State + '¦' + $a.Execute + '¦' + $a.Arguments + '¦' + $kind } }; " +
            "Get-CimInstance Win32_Service -Filter \"StartMode='Auto'\" -ErrorAction SilentlyContinue | " +
            "  Where-Object { $_.PathName -and $_.PathName -notmatch '\\\\Windows\\\\' -and $_.PathName -notmatch 'Windows Defender' } | " +
            "  ForEach-Object { 'SVC¦' + $_.Name + '¦' + $_.DisplayName + '¦' + $_.State + '¦' + $_.PathName }; " +
            "Get-CimInstance Win32_Service -Filter \"StartMode<>'Auto'\" -ErrorAction SilentlyContinue | " +
            "  Where-Object { $_.PathName -and $_.PathName -notmatch '\\\\Windows\\\\' -and $_.PathName -notmatch 'Windows Defender' } | " +
            "  ForEach-Object { $d = (Get-ItemProperty ('HKLM:\\SYSTEM\\CurrentControlSet\\Services\\' + $_.Name) -Name cleanWeStartup -ErrorAction SilentlyContinue).cleanWeStartup; if ($d) { 'SVCOFF¦' + $_.Name + '¦' + $_.DisplayName + '¦' + $_.State + '¦' + $_.PathName } }";
        var r = await Proc.PowerShellAsync(ps, 180);
        var lines = r.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var apps = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var l in lines.Where(l => l.StartsWith("APP" + Sep)))
        {
            var p = l.Split(Sep);
            if (p.Length >= 3) apps[p[1]] = p[2];
        }

        var list = new List<Entry>();

        // Aplikacije iz Storea (Teams, Spotify, Terminal…): vrijednost State 2/4 = uključeno, 0/1/3 = isključeno
        try
        {
            using var root = Reg.Open(StoreRoot);
            if (root != null)
                foreach (var fam in root.GetSubKeyNames())
                {
                    using var fk = root.OpenSubKey(fam);
                    if (fk == null) continue;
                    foreach (var task in fk.GetSubKeyNames())
                    {
                        using var tk = fk.OpenSubKey(task);
                        if (tk?.GetValue("State") is not int state) continue;
                        var title = apps.TryGetValue(fam, out var n) ? n : fam.Split('_')[0].Replace("Microsoft.", "");
                        list.Add(new Entry
                        {
                            Kind = "store", Name = title, Command = $"{fam} · {task}", Source = "Aplikacija iz Microsoft Storea",
                            StoreKey = $@"{StoreRoot}\{fam}\{task}", Enabled = state is 2 or 4, Product = title
                        });
                    }
                }
        }
        catch (Exception ex) { Log.Error("Store startup", ex); }

        foreach (var l in lines.Where(l => l.StartsWith("TASK" + Sep)))
        {
            var p = l.Split(Sep);
            if (p.Length < 7) continue;
            var exe = Environment.ExpandEnvironmentVariables(p[4].Trim('"'));
            var delayed = p[1].StartsWith("\\cleanWe\\Odgođeno", StringComparison.OrdinalIgnoreCase);
            list.Add(new Entry
            {
                Kind = "task", Name = p[2], TaskPath = p[1], TaskName = p[2], Command = (p[4] + " " + p[5]).Trim(), Exe = exe,
                Source = delayed ? "Odgođeno pokretanje (cleanWe)" : "Zakazani zadatak · " + p[1].Trim('\\'),
                Trigger = p[6] == "boot" ? "Pri pokretanju računala" : "Pri prijavi", Enabled = p[3] != "Disabled", Delayed = delayed,
                Broken = Path.IsPathRooted(exe) && !File.Exists(exe)
            });
        }

        foreach (var l in lines.Where(l => l.StartsWith("SVC" + Sep) || l.StartsWith("SVCOFF" + Sep)))
        {
            var p = l.Split(Sep);
            if (p.Length < 5) continue;
            list.Add(new Entry
            {
                Kind = "service", Name = p[2], Service = p[1], Command = p[4], Exe = ExtractExe(p[4]),
                Source = $"Servis · {p[1]} ({(p[3] == "Running" ? "radi" : "zaustavljen")})", Trigger = "Pri pokretanju računala",
                Enabled = l.StartsWith("SVC" + Sep)
            });
        }
        return list;
    }

    private static readonly string[] Keep = { "realtek", "nvidia", "intel", "amd ", "advanced micro devices", "synaptics", "elan", "logitech", "dolby", "waves", "conexant", "securityhealth", "windows security" };

    private ItemModel ToItem(Entry e)
    {
        var hay = $"{e.Company} {e.Name} {e.Product}".ToLowerInvariant();
        var keep = Keep.Any(k => hay.Contains(k));
        var kindText = e.Kind switch
        {
            "run" => "Registar (Run)", "runonce" => "Registar (RunOnce, jednokratno)", "folder" => "Mapa Startup",
            "store" => "Aplikacija iz Microsoft Storea", "task" => "Zakazani zadatak", "service" => "Servis", _ => e.Kind
        };

        var choices = new List<ChoiceModel>();
        void C(string id, string label, string sub, string badge = null, string tone = "info") => choices.Add(new ChoiceModel { Id = id, Label = label, Sub = sub, Badge = badge, Tone = tone });
        switch (e.Kind)
        {
            case "run":
            case "folder":
                if (e.Enabled) C("disable", "Isključi", "Program ostaje instaliran, samo se ne pokreće sam. Ponovno se uključuje jednim klikom.");
                else C("enable", "Uključi", "Program se ponovno pokreće s Windowsom.");
                if (e.Enabled) C("delay", "Odgodi 60 sekundi", "Pokreće se minutu nakon prijave, kad se sustav već učitao.");
                C("remove", "Ukloni iz pokretanja", "Briše unos. cleanWe prije brisanja sprema kopiju, pa se može vratiti poništavanjem sesije.", "Trajno", "warn");
                break;
            case "runonce":
                C("remove", "Ukloni", "Jednokratni unos koji bi se pokrenuo pri sljedećoj prijavi. cleanWe sprema kopiju.", "Trajno", "warn");
                break;
            case "store":
                C(e.Enabled ? "disable" : "enable", e.Enabled ? "Isključi" : "Uključi", e.Enabled ? "Aplikacija se više ne pokreće s Windowsom." : "Aplikacija se ponovno pokreće s Windowsom.");
                break;
            case "task":
                if (e.Enabled) C("disable", "Isključi zadatak", "Zadatak ostaje, ali se ne pokreće.");
                else C("enable", "Uključi zadatak", e.Delayed ? "Odgođeni program se ponovno pokreće minutu nakon prijave." : "Zadatak se ponovno pokreće.");
                C("remove", "Obriši zadatak", "Zadatak se briše. cleanWe prije toga sprema njegovu kopiju.", "Trajno", "warn");
                break;
            case "service":
                if (e.Enabled)
                {
                    C("manual", "Ručno pokretanje", "Servis se ne pokreće s Windowsom, ali ga program može pokrenuti kad ga treba.");
                    C("disabled", "Onemogući", "Servis se uopće ne može pokrenuti. Program kojemu pripada možda neće raditi.", "Oprez", "warn");
                }
                else C("auto", "Ponovno automatski", "Servis se opet pokreće s Windowsom.");
                break;
        }

        var status = e.Delayed && e.Enabled ? "Odgođeno" : e.Enabled ? "Aktivno" : "Neaktivno";
        var badge = e.Broken ? "Pokvaren unos" : keep ? "Ostavite" : e.Kind == "service" ? "Servis" : "";
        return new ItemModel
        {
            Id = $"st:{e.Kind}:{e.RunKey ?? e.FilePath ?? e.StoreKey ?? (e.TaskPath != null ? e.TaskPath + e.TaskName : null) ?? e.Service}:{e.Name}",
            Title = e.Product != null && e.Kind is "run" or "folder" && !e.Product.Equals(e.Name, StringComparison.OrdinalIgnoreCase) ? $"{e.Name} — {e.Product}" : e.Name,
            Sub = $"{e.Source}{(e.Company != null ? " · " + e.Company : "")}",
            Status = status, StatusTone = e.Enabled ? (status == "Odgođeno" ? "info" : "warn") : "neutral",
            StatusDetail = status switch
            {
                "Aktivno" => $"Aktivno — pokreće se automatski ({e.Trigger.ToLowerInvariant()}).",
                "Odgođeno" => "Odgođeno — pokreće se minutu nakon prijave.",
                _ => "Neaktivno — ne pokreće se automatski."
            },
            Badge = badge, Tone = e.Broken ? "bad" : keep ? "info" : "neutral", Rec = e.Broken,
            What = e.Broken
                ? "Unos pokazuje na program koji više ne postoji na računalu. Windows pri svakom pokretanju pokušava otvoriti nepostojeću datoteku. Sigurno ga je ukloniti."
                : keep ? "Ovo je dio drivera ili zaštite sustava (zvuk, grafika, touchpad, sigurnost). Preporučujemo ga ostaviti uključenim ili samo odgoditi."
                : e.Kind == "service" ? "Servis drugog proizvođača koji se pokreće s Windowsom i radi u pozadini. Ako ne trebate program kojemu pripada, prebacite ga na ručno pokretanje."
                : e.Kind == "task" ? "Zakazani zadatak koji se pokreće pri prijavi ili pri pokretanju računala. Često ga koriste programi za provjeru ažuriranja."
                : "Program se pokreće automatski pri prijavi u Windows. Ako ga ne trebate odmah, isključite ga ili odgodite: sustav će se brže pokretati i imat ćete više slobodnog RAM-a.",
            Facts = new()
            {
                new[] { "Vrsta", kindText },
                new[] { "Pokreće se", e.Trigger },
                new[] { "Izvor", e.Source },
                new[] { "Izdavač", e.Company ?? "—" },
                new[] { "Datoteka", e.Exe ?? "—" },
                new[] { "Datoteka postoji", e.Exe == null ? "—" : File.Exists(e.Exe) ? "Da" : "Ne" }
            },
            Tech = new[] { e.Command, e.RunKey ?? e.FilePath ?? e.StoreKey ?? (e.TaskPath != null ? e.TaskPath + e.TaskName : null) ?? (e.Service != null ? @"HKLM\SYSTEM\CurrentControlSet\Services\" + e.Service : null) }
                .Where(x => !string.IsNullOrEmpty(x)).ToList(),
            ChoiceLabel = "Što napraviti", Choices = choices,
            DefaultChoice = e.Broken && choices.Any(c => c.Id == "remove") ? "remove" : keep && choices.Any(c => c.Id == "delay") ? "delay" : choices[0].Id,
            Tag = e
        };
    }

    // ─────────────── Primjena ───────────────

    public async Task ApplyAsync(ItemModel item, ChoiceModel choice, Recorder rec)
    {
        var e = (Entry)item.Tag;
        var act = choice?.Id ?? item.DefaultChoice;
        switch (e.Kind, act)
        {
            case ("run" or "folder", "disable" or "enable"):
            {
                // StartupApproved: 12 bajtova, prvi bajt 02 = uključeno, 03 = isključeno (+ FILETIME)
                var data = new byte[12];
                data[0] = act == "disable" ? (byte)3 : (byte)2;
                BitConverter.GetBytes(DateTime.Now.ToFileTime()).CopyTo(data, 4);
                rec.SetValue(e.ApprovedKey, e.ValueName, RegistryValueKind.Binary, data);
                rec.Say($"  {e.Name}: {(act == "disable" ? "isključeno" : "uključeno")}");
                break;
            }
            case ("run" or "folder" or "runonce", "remove"):
                RemoveEntry(e, rec);
                break;
            case ("run" or "folder", "delay"):
                await DelayAsync(e, rec);
                break;
            case ("store", _):
                rec.SetValue(e.StoreKey, "State", RegistryValueKind.DWord, act == "disable" ? 1 : 2);
                rec.Say($"  {e.Name}: {(act == "disable" ? "isključeno" : "uključeno")}");
                break;
            case ("task", "disable" or "enable"):
            {
                var cmd = act == "disable" ? "Disable-ScheduledTask" : "Enable-ScheduledTask";
                var back = act == "disable" ? "Enable-ScheduledTask" : "Disable-ScheduledTask";
                var r = await Proc.PowerShellAsync($"{cmd} -TaskPath {Proc.Quote(e.TaskPath)} -TaskName {Proc.Quote(e.TaskName)} -ErrorAction Stop | Out-Null; 'OK'", 60);
                if (!r.Output.Contains("OK")) throw new Exception("Zadatak nije promijenjen: " + r.Output.Trim());
                rec.UndoPowerShell($"{back} -TaskPath {Proc.Quote(e.TaskPath)} -TaskName {Proc.Quote(e.TaskName)} -ErrorAction SilentlyContinue | Out-Null");
                rec.Say($"  Zadatak {e.TaskName}: {(act == "disable" ? "isključen" : "uključen")}");
                break;
            }
            case ("task", "remove"):
            {
                var dir = Path.Combine(Paths.Backups, "Tasks");
                Directory.CreateDirectory(dir);
                var xml = Path.Combine(dir, $"{DateTime.Now:yyyyMMdd-HHmmss}-{Paths.Safe(e.TaskName)}.xml");
                var r = await Proc.PowerShellAsync(
                    $"Export-ScheduledTask -TaskPath {Proc.Quote(e.TaskPath)} -TaskName {Proc.Quote(e.TaskName)} -ErrorAction Stop | Set-Content -Path {Proc.Quote(xml)} -Encoding Unicode; " +
                    $"Unregister-ScheduledTask -TaskPath {Proc.Quote(e.TaskPath)} -TaskName {Proc.Quote(e.TaskName)} -Confirm:$false -ErrorAction Stop; 'OK'", 60);
                if (!r.Output.Contains("OK")) throw new Exception("Zadatak nije obrisan: " + r.Output.Trim());
                rec.UndoPowerShell($"Register-ScheduledTask -Xml (Get-Content -Raw -Path {Proc.Quote(xml)}) -TaskPath {Proc.Quote(e.TaskPath)} -TaskName {Proc.Quote(e.TaskName)} -Force | Out-Null");
                rec.Say($"  Zadatak {e.TaskName} je obrisan (kopija: {xml})");
                break;
            }
            case ("service", _):
            {
                var target = act switch { "disabled" => "Disabled", "auto" => "Automatic", _ => "Manual" };
                await Services.SetStartupAsync(e.Service, target, rec);
                // Oznaka da je cleanWe isključio servis, da ga popis i dalje prikazuje (kao „Neaktivno”).
                var key = $@"HKLM\SYSTEM\CurrentControlSet\Services\{e.Service}";
                if (act == "auto") rec.DeleteValue(key, "cleanWeStartup");
                else rec.SetValue(key, "cleanWeStartup", RegistryValueKind.DWord, 1);
                rec.Say($"  Servis {e.Name}: {(act == "auto" ? "automatski" : act == "disabled" ? "onemogućen" : "ručno pokretanje")}");
                break;
            }
            default:
                throw new Exception($"Radnja „{act}” nije podržana za ovu vrstu stavke.");
        }
    }

    private static void RemoveEntry(Entry e, Recorder rec)
    {
        if (e.FilePath != null)
        {
            var backup = Path.Combine(Paths.Backups, "Startup", DateTime.Now.ToString("yyyyMMdd-HHmmss"));
            Directory.CreateDirectory(backup);
            var dest = Path.Combine(backup, Path.GetFileName(e.FilePath));
            File.Move(e.FilePath, dest, true);
            rec.UndoCommand($"move /y \"{dest}\" \"{e.FilePath}\"");
        }
        else rec.DeleteValue(e.RunKey, e.ValueName);
        rec.Say($"  {e.Name}: uklonjeno iz pokretanja (kopija je spremljena)");
    }

    private static async Task DelayAsync(Entry e, Recorder rec)
    {
        var task = $"cleanWe\\Odgođeno\\{Paths.Safe(e.Name)}";
        string file, args;
        if (e.FilePath != null)
        {
            var dir = Path.Combine(Paths.Data, "Delayed");
            Directory.CreateDirectory(dir);
            var copy = Path.Combine(dir, Path.GetFileName(e.FilePath));
            File.Copy(e.FilePath, copy, true);
            file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            args = $"\"{copy}\"";
        }
        else (file, args) = SplitCommand(Environment.ExpandEnvironmentVariables(e.Command));
        var user = System.Security.SecurityElement.Escape(Environment.UserDomainName + "\\" + Environment.UserName);
        var xml = $@"<?xml version=""1.0"" encoding=""UTF-16""?>
<Task version=""1.2"" xmlns=""http://schemas.microsoft.com/windows/2004/02/mit/task"">
  <Triggers><LogonTrigger><Enabled>true</Enabled><Delay>PT60S</Delay><UserId>{user}</UserId></LogonTrigger></Triggers>
  <Principals><Principal id=""Author""><UserId>{user}</UserId><LogonType>InteractiveToken</LogonType><RunLevel>LeastPrivilege</RunLevel></Principal></Principals>
  <Settings><MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy><DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries><StopIfGoingOnBatteries>false</StopIfGoingOnBatteries><ExecutionTimeLimit>PT0S</ExecutionTimeLimit></Settings>
  <Actions Context=""Author""><Exec><Command>{System.Security.SecurityElement.Escape(file)}</Command><Arguments>{System.Security.SecurityElement.Escape(args)}</Arguments></Exec></Actions>
</Task>";
        var xf = Path.Combine(Paths.Data, "delay-task.xml");
        File.WriteAllText(xf, xml, System.Text.Encoding.Unicode);
        var r = await Proc.CmdAsync($"schtasks /Create /TN \"{task}\" /XML \"{xf}\" /F", 60);
        if (!r.Ok) throw new Exception("Zakazani zadatak nije stvoren: " + r.Output.Trim());
        rec.UndoCommand($"schtasks /Delete /TN \"{task}\" /F");
        RemoveEntry(e, rec);
        rec.Say($"  {e.Name}: pokreće se 60 sekundi nakon prijave");
    }

    // ─────────────── Pomoćno ───────────────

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

    public static string ShortcutTargetPublic(string lnk)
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
