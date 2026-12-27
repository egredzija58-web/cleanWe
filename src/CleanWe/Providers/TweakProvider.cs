using System.Text.Json;
using CleanWe.Core;
using Microsoft.Win32;

namespace CleanWe.Providers;

public sealed class TweakFile
{
    public List<CategoryDef> Categories { get; set; } = new();
    public List<TweakDef> Tweaks { get; set; } = new();
}

public sealed class CategoryDef
{
    public string Id { get; set; }
    public string Name { get; set; }
    public string Group { get; set; }
    public string Icon { get; set; }
    public string Desc { get; set; }
}

public sealed class RegDef
{
    public string Path { get; set; }
    public string Name { get; set; }
    public string Type { get; set; } = "DWord";
    public JsonElement Value { get; set; }
    public bool Delete { get; set; }
}

public sealed class ServiceDef
{
    public string Name { get; set; }
    public string Startup { get; set; } // Manual | Disabled | Automatic | AutomaticDelayed
}

public sealed class CommandDef
{
    public string Run { get; set; }
    public string Undo { get; set; }
    public string Shell { get; set; } = "cmd"; // cmd | ps
}

public sealed class FirewallDef
{
    public string Name { get; set; }
    public string Service { get; set; }
    public string Program { get; set; }
}

public sealed class ChoiceDef
{
    public string Id { get; set; }
    public string Label { get; set; }
    public string Sub { get; set; }
    public string Badge { get; set; }
    public string Tone { get; set; }
    public List<string> Servers { get; set; }
}

public sealed class TweakDef
{
    public string Id { get; set; }
    public string Category { get; set; }
    public string Title { get; set; }
    public string Sub { get; set; }
    public string Badge { get; set; }
    public string Tone { get; set; } = "ok";
    public bool Rec { get; set; }
    public string What { get; set; }
    public List<string[]> Facts { get; set; } = new();
    public List<string> Tech { get; set; } = new();
    public string TechLabel { get; set; }
    public int MinBuild { get; set; }
    public List<string> Preset { get; set; }
    public bool InfoOnly { get; set; }
    public string Link { get; set; }
    public List<RegDef> Registry { get; set; } = new();
    public List<ServiceDef> Services { get; set; } = new();
    public List<string> Tasks { get; set; } = new();
    public List<string> Appx { get; set; } = new();
    public List<CommandDef> Commands { get; set; } = new();
    public List<FirewallDef> Firewall { get; set; } = new();
    public string Special { get; set; }
    /// <summary>Posebna provjera stanja (hiber, power, dns, guard, nvtel, defender-rt, defcloud, firewall, tamper, onedrive).</summary>
    public string Check { get; set; }
    /// <summary>
    /// "off" (zadano): promjena nešto isključuje → kad je primijenjena, stanje je „Neaktivno”.
    /// "on": promjena nešto uključuje/dodaje (npr. Start lijevo, pravilo vatrozida) → kad je primijenjena, stanje je „Aktivno”.
    /// </summary>
    public string Polarity { get; set; } = "off";
    public bool ExplorerRestart { get; set; }
    public string NotReversible { get; set; }
    public string ChoiceLabel { get; set; }
    public List<ChoiceDef> Choices { get; set; }
}

/// <summary>Kategorije čije su stavke opisane u Data/tweaks.json (kao winutil).</summary>
public sealed class TweakProvider : ICategoryProvider
{
    private static TweakFile _file;
    public static TweakFile File => _file ??= Json.Embedded<TweakFile>("tweaks.json");

    private readonly CategoryDef _cat;
    public TweakProvider(CategoryDef cat) { _cat = cat; }

    public string Id => _cat.Id;
    public string Name => _cat.Name;
    public string Group => _cat.Group;
    public string Icon => _cat.Icon;
    public string Description => _cat.Desc;

    public Task<List<ItemModel>> LoadAsync()
    {
        var items = File.Tweaks
            .Where(t => t.Category == Id && WinInfo.Build >= t.MinBuild)
            .Select(ToItem)
            .ToList();
        // Pakete s nedostupnim stavkama (npr. na Windowsu 10) svodimo na ono što postoji.
        var ids = items.Select(i => i.Id).ToHashSet();
        foreach (var i in items.Where(i => i.Preset != null)) i.Preset = i.Preset.Where(ids.Contains).ToList();
        return Task.FromResult(items.Where(i => i.Preset == null || i.Preset.Count > 0).ToList());
    }

    private static ItemModel ToItem(TweakDef t)
    {
        var item = new ItemModel
        {
            Id = t.Id, Title = t.Title, Sub = t.Sub, Badge = t.Badge, Tone = t.Tone, Rec = t.Rec, What = t.What,
            Facts = t.Facts ?? new(), Tech = t.Tech ?? new(), TechLabel = t.TechLabel, Preset = t.Preset,
            InfoOnly = t.InfoOnly, Link = t.Link, ChoiceLabel = t.ChoiceLabel, Tag = t,
            Choices = t.Choices?.Select(c => new ChoiceModel { Id = c.Id, Label = c.Label, Sub = c.Sub, Badge = c.Badge, Tone = c.Tone ?? "info", Tag = c }).ToList()
        };
        if (t.Id == "editionnote")
        {
            item.Facts = new()
            {
                new[] { "Ovo izdanje", WinInfo.EditionName },
                new[] { "Najniža razina", WinInfo.SupportsTelemetryOff ? "Isključeno (0)" : "Obavezno (1)" },
                new[] { "Trenutno postavljeno", Reg.Get(@"HKLM\SOFTWARE\Policies\Microsoft\Windows\DataCollection", "AllowTelemetry")?.ToString() ?? "Nije postavljeno (zadano)" }
            };
        }
        return item;
    }

    public async Task ApplyAsync(ItemModel item, ChoiceModel choice, Recorder rec)
    {
        var t = (TweakDef)item.Tag;
        if (t.InfoOnly) return;

        if (t.Special == "defender-rt")
        {
            var tp = await Proc.PowerShellAsync("try { (Get-MpComputerStatus -ErrorAction Stop).IsTamperProtected } catch { 'X' }", 60);
            if (tp.Output.Trim().StartsWith("True", StringComparison.OrdinalIgnoreCase))
            {
                Proc.OpenUrl("windowsdefender://threatsettings");
                throw new Exception("Uključena je „Zaštita od neovlaštenih promjena” (Tamper Protection). Otvorio sam Sigurnost sustava Windows: isključite je ondje pa ponovno kliknite Primijeni.");
            }
        }

        foreach (var r in t.Registry)
        {
            var path = r.Path.Replace("{USER}", Environment.UserName);
            if (r.Delete) { rec.DeleteValue(path, r.Name); continue; }
            var kind = Reg.ParseKind(r.Type);
            rec.SetValue(path, r.Name ?? "", kind, ConvertValue(r.Value, kind));
        }

        foreach (var s in t.Services) await Services.SetStartupAsync(s.Name, s.Startup, rec);

        foreach (var task in t.Tasks) await Tasks.DisableAsync(task, rec);

        if (t.Appx.Count > 0) await Appx.RemoveAsync(t.Appx, rec);

        foreach (var c in t.Commands)
        {
            rec.Say("  " + c.Run);
            var r = c.Shell == "ps"
                ? await Proc.PowerShellAsync(Environment.ExpandEnvironmentVariables(c.Run), 3600, l => rec.Say("    " + l))
                : await Proc.CmdAsync(Environment.ExpandEnvironmentVariables(c.Run), 3600, l => rec.Say("    " + l));
            if (!string.IsNullOrEmpty(c.Undo))
            {
                if (c.Shell == "ps") rec.UndoPowerShell(c.Undo); else rec.UndoCommand(c.Undo);
            }
        }

        foreach (var f in t.Firewall) await Firewall.BlockAsync(f, rec);

        switch (t.Special)
        {
            case "powerplan": await Specials.PowerPlanAsync(rec); break;
            case "dns": await Specials.DnsAsync((ChoiceDef)choice?.Tag ?? t.Choices[0], rec); break;
            case "onedrive": await Specials.RemoveOneDriveAsync(rec); break;
            case "guard": await Specials.InstallGuardAsync(rec); break;
            case "temp": await Specials.CleanTempAsync(rec); break;
            case "wu": await Specials.WindowsUpdateAsync(choice?.Id ?? "off", rec); break;
            case "region-eu": await Specials.RegionEuAsync(rec); break;
            case "edge-uninstall": await Specials.UninstallEdgeAsync(rec); break;
            case "defender-rt":
                await Proc.PowerShellAsync("Set-MpPreference -DisableRealtimeMonitoring $true", 120);
                rec.UndoPowerShell("Set-MpPreference -DisableRealtimeMonitoring $false");
                rec.Say("  Skeniranje u stvarnom vremenu je isključeno.");
                break;
        }

        if (!string.IsNullOrEmpty(t.NotReversible)) rec.NotReversible(t.NotReversible);
        if (t.ExplorerRestart) rec.NeedsExplorerRestart = true;
    }


    // ───────────── Provjera stanja na računalu ─────────────

    private const string HighPerf = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c";

    public async Task ScanAsync(List<ItemModel> items)
    {
        var defs = items.Select(i => i.Tag).OfType<TweakDef>().ToList();
        var appx = defs.SelectMany(d => d.Appx).Distinct().ToList();
        var tasks = defs.SelectMany(d => d.Tasks).Distinct().ToList();
        var fw = defs.SelectMany(d => d.Firewall).Select(f => f.Name).Distinct().ToList();
        var checks = defs.Select(d => d.Check).Where(c => c != null).ToHashSet();

        var ps = new System.Text.StringBuilder();
        if (appx.Count > 0)
            ps.Append("$n=@(" + string.Join(",", appx.Select(Proc.Quote)) + "); Get-AppxPackage -AllUsers -ErrorAction SilentlyContinue | Where-Object { $n -contains $_.Name } | ForEach-Object { 'APPX|' + $_.Name }; ");
        foreach (var t in tasks)
        {
            var i = t.LastIndexOf('\\');
            ps.Append($"$x=Get-ScheduledTask -TaskPath {Proc.Quote(t[..(i + 1)])} -TaskName {Proc.Quote(t[(i + 1)..])} -ErrorAction SilentlyContinue; if($x){{ 'TASK|{t.Replace("'", "''")}|' + $x.State }}; ");
        }
        foreach (var f in fw)
            ps.Append($"if(Get-NetFirewallRule -DisplayName {Proc.Quote(f)} -ErrorAction SilentlyContinue){{ 'FW|{f.Replace("'", "''")}' }}; ");
        if (checks.Overlaps(new[] { "defender-rt", "defcloud" }))
            ps.Append("try { $m=Get-MpPreference -ErrorAction Stop; 'DEFRT|' + $m.DisableRealtimeMonitoring; 'DEFMAPS|' + $m.MAPSReporting } catch {}; ");
        if (checks.Contains("tamper"))
            ps.Append("try { 'TAMPER|' + (Get-MpComputerStatus -ErrorAction Stop).IsTamperProtected } catch {}; ");
        if (checks.Contains("firewall"))
            ps.Append("try { 'FWON|' + @(Get-NetFirewallProfile -ErrorAction Stop | Where-Object Enabled).Count } catch {}; ");
        if (checks.Contains("nvtel"))
            ps.Append("$a=@(Get-ScheduledTask -TaskName 'NvTmRep*' -ErrorAction SilentlyContinue); 'NVT|' + $a.Count + '|' + @($a | Where-Object State -ne 'Disabled').Count; ");
        if (checks.Contains("dns"))
            ps.Append("Get-NetAdapter -ErrorAction SilentlyContinue | Where-Object Status -eq 'Up' | ForEach-Object { 'DNS|' + ((Get-DnsClientServerAddress -InterfaceIndex $_.ifIndex -AddressFamily IPv4).ServerAddresses -join ',') }; ");
        if (checks.Contains("ie"))
            ps.Append("try { 'IE|' + (Get-WindowsOptionalFeature -Online -FeatureName Internet-Explorer-Optional-amd64 -ErrorAction Stop).State } catch { 'IE|none' }; ");
        if (checks.Contains("reserved"))
            ps.Append("try { 'RES|' + (Get-WindowsReservedStorageState -ErrorAction Stop).ReservedStorageState } catch {}; ");
        if (checks.Contains("guard"))
            ps.Append("if(Get-ScheduledTask -TaskPath '\\cleanWe\\' -TaskName 'Guard' -ErrorAction SilentlyContinue){ 'GUARD|1' }; ");

        var lines = new List<string>();
        if (ps.Length > 0) lines = (await Proc.PowerShellAsync(ps.ToString(), 180)).Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        string Get(string key) => lines.FirstOrDefault(l => l.StartsWith(key + "|"))?[(key.Length + 1)..];
        var installedAppx = lines.Where(l => l.StartsWith("APPX|")).Select(l => l[5..]).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var taskState = lines.Where(l => l.StartsWith("TASK|")).Select(l => l.Split('|')).Where(p => p.Length == 3).ToDictionary(p => p[1], p => p[2], StringComparer.OrdinalIgnoreCase);
        var fwRules = lines.Where(l => l.StartsWith("FW|")).Select(l => l[3..]).ToHashSet(StringComparer.OrdinalIgnoreCase);

        string power = null;
        if (checks.Contains("power")) power = (await Proc.CmdAsync("powercfg /getactivescheme", 30)).Output;
        string lastAccess = null;
        if (checks.Contains("lastaccess")) lastAccess = (await Proc.CmdAsync("fsutil behavior query disablelastaccess", 30)).Output;

        var applied = new Dictionary<string, bool>();
        foreach (var item in items)
        {
            if (item.Tag is not TweakDef t) continue;
            item.SetStatus(null, "neutral", null);
            try { Evaluate(item, t); } catch (Exception ex) { Log.Error("Scan " + t.Id, ex); }
        }

        // Paketi: primijenjeni ako su primijenjene sve njihove stavke.
        foreach (var p in items.Where(i => i.Preset != null))
        {
            var members = items.Where(i => p.Preset.Contains(i.Id)).ToList();
            var done = members.Count(m => applied.TryGetValue(m.Id, out var a) && a);
            if (done == members.Count) p.SetStatus("Aktivno", "ok", "Aktivno — sve promjene iz paketa su primijenjene.");
            else if (done == 0) p.SetStatus("Neaktivno", "neutral", "Neaktivno — nijedna promjena iz paketa još nije primijenjena.");
            else p.SetStatus("Djelomično", "warn", $"Djelomično — primijenjeno {done} od {members.Count} promjena iz paketa.");
        }

        void Evaluate(ItemModel item, TweakDef t)
        {
            // Stanje opisuje samu stvar u Windowsu: ako promjena nešto isključuje, nakon primjene piše „Neaktivno”.
            void Active(bool done, string extra = null)
            {
                applied[item.Id] = done;
                if (t.Polarity == "on")
                    item.SetStatus(done ? "Aktivno" : "Neaktivno", done ? "ok" : "neutral",
                        (done ? "Aktivno — ova promjena je primijenjena." : "Neaktivno — ova promjena još nije primijenjena.") + extra);
                else
                    item.SetStatus(done ? "Neaktivno" : "Aktivno", done ? "ok" : "neutral",
                        (done ? "Neaktivno — isključeno, promjena je uspješno primijenjena." : "Aktivno — još je uključeno u Windowsu; ova promjena bi ga isključila.") + extra);
            }

            switch (t.Check)
            {
                case "wu":
                {
                    var au = @"HKLM\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate\AU";
                    var off = Reg.Get(au, "NoAutoUpdate") is int nau && nau == 1 && Reg.Get(@"HKLM\SYSTEM\CurrentControlSet\Services\wuauserv", "Start") is int ws && ws == 4;
                    var notify = !off && Reg.Get(au, "AUOptions") is int ao && ao == 2;
                    if (off) item.SetStatus("Isključen", "warn", "Windows Update je potpuno isključen. Uključite ga ovdje kad vam odgovara.");
                    else if (notify) item.SetStatus("Samo obavijesti", "info", "Windows Update samo javlja da postoje ažuriranja; ništa ne preuzima ni instalira sam.");
                    else item.SetStatus("Uključen", "neutral", "Windows Update radi normalno (zadano).");
                    item.DefaultChoice = off ? "on" : "off";
                    return;
                }
                case "edge":
                {
                    var exe = Specials.EdgeExe();
                    item.SetStatus(exe != null ? "Instalirano" : "Deinstalirano", exe != null ? "neutral" : "ok",
                        exe != null ? "Microsoft Edge je instaliran." : "Microsoft Edge je uklonjen (WebView2 ostaje).");
                    return;
                }
                case "region": Active(Specials.IsEeaRegion(), $" (regija: {Specials.RegionCode() ?? "nepoznata"})"); return;
                case "ie":
                {
                    var st = Get("IE");
                    if (st == null || st == "none") { item.SetStatus("Nije prisutan", "ok", "Internet Explorer nije instaliran na ovom računalu."); return; }
                    Active(!st.StartsWith("Enabled", StringComparison.OrdinalIgnoreCase));
                    return;
                }
                case "reserved":
                {
                    var st = Get("RES");
                    if (st == null) return;
                    Active(st.StartsWith("Disabled", StringComparison.OrdinalIgnoreCase));
                    return;
                }
                case "lastaccess":
                    if (lastAccess == null) return;
                    // 1 = korisnik isključio, 3 = sustav isključio; 0/2 = uključeno
                    Active(System.Text.RegularExpressions.Regex.IsMatch(lastAccess, @"=\s*[13]\b"));
                    return;
                case "hiber": Active(Reg.Get(@"HKLM\SYSTEM\CurrentControlSet\Control\Power", "HibernateEnabled") is int h && h == 0); return;
                case "power": Active(power?.Contains(HighPerf, StringComparison.OrdinalIgnoreCase) == true); return;
                case "guard": Active(Get("GUARD") != null); return;
                case "defender-rt": Active(Get("DEFRT")?.StartsWith("True", StringComparison.OrdinalIgnoreCase) == true); return;
                case "defcloud": Active(Get("DEFMAPS") == "0"); return;
                case "firewall": Active(Get("FWON") == "0"); return;
                case "tamper":
                    var tp = Get("TAMPER");
                    if (tp == null) return;
                    var on = tp.StartsWith("True", StringComparison.OrdinalIgnoreCase);
                    item.SetStatus(on ? "Uključena" : "Isključena", on ? "ok" : "warn", on ? "Zaštita od neovlaštenih promjena je uključena." : "Zaštita od neovlaštenih promjena je isključena.");
                    return;
                case "nvtel":
                    var nv = Get("NVT")?.Split('|');
                    if (nv == null || nv[0] == "0") { item.SetStatus("Nije potrebno", "neutral", "NVIDIA zadaci za telemetriju nisu pronađeni na ovom računalu."); return; }
                    Active(nv.Length > 1 && nv[1] == "0");
                    return;
                case "onedrive":
                    var od = new[]
                    {
                        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\OneDrive\OneDrive.exe"),
                        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Microsoft OneDrive\OneDrive.exe")
                    }.Any(System.IO.File.Exists);
                    item.SetStatus(od ? "Instalirano" : "Deinstalirano", od ? "neutral" : "ok", od ? "Instalirano — može se ukloniti." : "Već je deinstalirano.");
                    return;
                case "dns":
                    var dns = lines.Where(l => l.StartsWith("DNS|")).Select(l => l[4..]).ToList();
                    var match = t.Choices?.FirstOrDefault(c => c.Servers.Any(sv => dns.Any(d => d.Contains(sv))));
                    Active(match != null, match != null ? $" ({match.Label})" : "");
                    return;
            }

            if (t.Appx.Count > 0)
            {
                var inst = t.Appx.Where(installedAppx.Contains).ToList();
                if (inst.Count == 0) item.SetStatus("Deinstalirano", "ok", "Već je uklonjeno s računala.");
                else item.SetStatus("Instalirano", "neutral", "Instalirano — može se ukloniti: " + string.Join(", ", inst));
                return;
            }

            var results = new List<bool>();
            foreach (var r in t.Registry.Where(r => !r.Delete))
            {
                var kind = Reg.ParseKind(r.Type);
                results.Add(Reg.Matches(r.Path.Replace("{USER}", Environment.UserName), r.Name ?? "", Reg.Serialize(ConvertValue(r.Value, kind), kind), kind));
            }
            foreach (var sv in t.Services)
            {
                var start = Reg.Get($@"HKLM\SYSTEM\CurrentControlSet\Services\{sv.Name}", "Start");
                if (start is not int st) continue; // servis ne postoji
                var want = sv.Startup.ToLowerInvariant() switch { "disabled" => 4, "manual" => 3, _ => 2 };
                results.Add(st == want || (want == 3 && st == 4));
            }
            foreach (var task in t.Tasks)
                if (taskState.TryGetValue(task, out var state)) results.Add(state == "Disabled");
            foreach (var f in t.Firewall)
                if (!string.IsNullOrEmpty(f.Service) || System.IO.File.Exists(Environment.ExpandEnvironmentVariables(f.Program ?? ""))) results.Add(fwRules.Contains(f.Name));

            if (results.Count == 0) return; // radnja bez stanja (SFC, čišćenje…)
            var ok = results.Count(x => x);
            if (ok == results.Count) Active(true);
            else if (ok == 0) Active(false);
            else { applied[item.Id] = false; item.SetStatus("Djelomično", "warn", $"Djelomično — primijenjeno {ok} od {results.Count} dijelova ove promjene (možda ih je Windows vratio ili neki dio nije uspio)."); }
        }
    }

    private static object ConvertValue(JsonElement v, RegistryValueKind kind)
    {
        switch (kind)
        {
            case RegistryValueKind.DWord:
                return v.ValueKind == JsonValueKind.Number ? unchecked((int)v.GetInt64()) : int.Parse(v.GetString()!);
            case RegistryValueKind.QWord:
                return v.ValueKind == JsonValueKind.Number ? v.GetInt64() : long.Parse(v.GetString()!);
            case RegistryValueKind.Binary:
                return v.GetString()!.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(h => Convert.ToByte(h, 16)).ToArray();
            case RegistryValueKind.MultiString:
                return v.EnumerateArray().Select(e => e.GetString()).ToArray();
            default:
                return v.ValueKind == JsonValueKind.String ? v.GetString() : v.ToString();
        }
    }
}

public static class Services
{
    public static async Task SetStartupAsync(string name, string startup, Recorder rec)
    {
        var key = $@"HKLM\SYSTEM\CurrentControlSet\Services\{name}";
        var start = Reg.Get(key, "Start");
        if (start == null) { rec.Say($"  Servis {name} ne postoji, preskačem."); return; }
        var delayed = Reg.Get(key, "DelayedAutostart") is int d && d == 1;
        var prev = (int)start switch
        {
            2 => delayed ? "delayed-auto" : "auto",
            3 => "demand",
            4 => "disabled",
            _ => null
        };
        var target = startup.ToLowerInvariant() switch
        {
            "manual" => "demand",
            "disabled" => "disabled",
            "automatic" => "auto",
            "automaticdelayed" => "delayed-auto",
            _ => "demand"
        };
        if (prev == target) return;
        rec.Say($"  Servis {name} → {startup}");
        var r = await Proc.CmdAsync($"sc config \"{name}\" start= {target}", 60);
        if (r.Ok && prev != null) rec.UndoCommand($"sc config \"{name}\" start= {prev}");
        if (r.Ok) rec.Change.Applied.Add(new UndoStep { Type = "Service", Name = name, Value = target });
        if (target == "disabled") await Proc.CmdAsync($"sc stop \"{name}\"", 60);
    }
}

public static class Tasks
{
    public static async Task DisableAsync(string fullPath, Recorder rec)
    {
        var i = fullPath.LastIndexOf('\\');
        var path = fullPath[..(i + 1)];
        var name = fullPath[(i + 1)..];
        var ps = $"$t = Get-ScheduledTask -TaskPath {Proc.Quote(path)} -TaskName {Proc.Quote(name)} -ErrorAction SilentlyContinue; " +
                 "if ($t) { if ($t.State -ne 'Disabled') { $null = $t | Disable-ScheduledTask; 'DISABLED' } else { 'ALREADY' } } else { 'MISSING' }";
        var r = await Proc.PowerShellAsync(ps, 120);
        if (r.Output.Contains("DISABLED"))
        {
            rec.Say($"  Zadatak isključen: {name}");
            rec.UndoPowerShell($"Get-ScheduledTask -TaskPath {Proc.Quote(path)} -TaskName {Proc.Quote(name)} -ErrorAction SilentlyContinue | Enable-ScheduledTask | Out-Null");
        }
    }

    /// <summary>Isključuje sve zadatke čije ime odgovara uzorku (npr. NvTmRep*).</summary>
    public static async Task DisableWildcardAsync(string pattern, Recorder rec)
    {
        var ps = $"Get-ScheduledTask -TaskName {Proc.Quote(pattern)} -ErrorAction SilentlyContinue | Where-Object State -ne 'Disabled' | ForEach-Object {{ $null = $_ | Disable-ScheduledTask; $_.TaskPath + '|' + $_.TaskName }}";
        var r = await Proc.PowerShellAsync(ps, 120);
        foreach (var line in r.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var p = line.Split('|');
            if (p.Length != 2) continue;
            rec.UndoPowerShell($"Get-ScheduledTask -TaskPath {Proc.Quote(p[0])} -TaskName {Proc.Quote(p[1])} -ErrorAction SilentlyContinue | Enable-ScheduledTask | Out-Null");
        }
    }
}

public static class Appx
{
    public static async Task RemoveAsync(List<string> names, Recorder rec)
    {
        var list = string.Join(",", names.Select(Proc.Quote));
        var ps = "$names = @(" + list + "); foreach ($n in $names) { " +
                 "$p = Get-AppxPackage -AllUsers -Name $n -ErrorAction SilentlyContinue; " +
                 "foreach ($x in $p) { try { Remove-AppxPackage -Package $x.PackageFullName -AllUsers -ErrorAction Stop; 'REMOVED|' + $x.Name } catch { try { Remove-AppxPackage -Package $x.PackageFullName -ErrorAction Stop; 'REMOVED|' + $x.Name } catch { 'FAILED|' + $x.Name } } }; " +
                 "Get-AppxProvisionedPackage -Online -ErrorAction SilentlyContinue | Where-Object DisplayName -eq $n | ForEach-Object { try { $null = Remove-AppxProvisionedPackage -Online -PackageName $_.PackageName -AllUsers -ErrorAction Stop } catch {} } }";
        var r = await Proc.PowerShellAsync(ps, 1800);
        var removed = new List<string>();
        foreach (var line in r.Output.Split('\n', StringSplitOptions.TrimEntries))
        {
            if (line.StartsWith("REMOVED|"))
            {
                removed.Add(line[8..]);
                rec.Say("  Uklonjeno: " + line[8..]);
                rec.Change.Applied.Add(new UndoStep { Type = "Appx", Name = line[8..] });
            }
            else if (line.StartsWith("FAILED|")) rec.Say("  ⚠ Nije uklonjeno: " + line[7..]);
        }
        if (removed.Count > 0)
        {
            // Pokušaj vraćanja: ponovna registracija iz WindowsApps (ako je paket još prisutan), inače ostaje Microsoft Store.
            var back = string.Join(",", removed.Distinct().Select(Proc.Quote));
            rec.UndoPowerShell("foreach ($n in @(" + back + ")) { Get-AppxPackage -AllUsers -Name $n -ErrorAction SilentlyContinue | ForEach-Object { try { Add-AppxPackage -DisableDevelopmentMode -Register (Join-Path $_.InstallLocation 'AppXManifest.xml') -ErrorAction Stop } catch {} } }");
            rec.AddUndo(new UndoStep { Type = "Note", Note = "Aplikacije koje se ne vrate automatski mogu se ponovno instalirati iz Microsoft Storea: " + string.Join(", ", removed.Distinct()) });
        }
    }
}

public static class Firewall
{
    public static async Task BlockAsync(FirewallDef f, Recorder rec)
    {
        string target;
        if (!string.IsNullOrEmpty(f.Service)) target = $"-Service {Proc.Quote(f.Service)}";
        else
        {
            var path = Environment.ExpandEnvironmentVariables(f.Program ?? "");
            if (!File.Exists(path)) return; // program nije instaliran
            target = $"-Program {Proc.Quote(path)}";
        }
        var ps = $"Remove-NetFirewallRule -DisplayName {Proc.Quote(f.Name)} -ErrorAction SilentlyContinue; " +
                 $"New-NetFirewallRule -DisplayName {Proc.Quote(f.Name)} -Group 'cleanWe' -Direction Outbound -Action Block {target} | Out-Null; 'OK'";
        var r = await Proc.PowerShellAsync(ps, 120);
        if (r.Output.Contains("OK"))
        {
            rec.Say("  Pravilo vatrozida: " + f.Name);
            rec.UndoPowerShell($"Remove-NetFirewallRule -DisplayName {Proc.Quote(f.Name)} -ErrorAction SilentlyContinue");
        }
    }
}

public static class Specials
{
    public static async Task PowerPlanAsync(Recorder rec)
    {
        var cur = await Proc.CmdAsync("powercfg /getactivescheme", 30);
        var m = System.Text.RegularExpressions.Regex.Match(cur.Output, @"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}");
        // Visoke performanse (ugrađeni plan). Ako je skriven, stvori ga iz predloška.
        const string high = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c";
        var r = await Proc.CmdAsync($"powercfg /setactive {high}", 30);
        if (!r.Ok)
        {
            var dup = await Proc.CmdAsync($"powercfg -duplicatescheme {high}", 30);
            var g = System.Text.RegularExpressions.Regex.Match(dup.Output, @"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}");
            if (g.Success) r = await Proc.CmdAsync($"powercfg /setactive {g.Value}", 30);
        }
        rec.Say(r.Ok ? "  Plan napajanja: Visoke performanse" : "  ⚠ Plan napajanja nije promijenjen (ovo računalo ga možda ne podržava).");
        if (m.Success) rec.UndoCommand($"powercfg /setactive {m.Value}");
    }

    public static async Task DnsAsync(ChoiceDef choice, Recorder rec)
    {
        // Zapamti postojeće DNS postavke svih aktivnih adaptera.
        var before = await Proc.PowerShellAsync(
            "Get-NetAdapter | Where-Object Status -eq 'Up' | ForEach-Object { $i=$_.ifIndex; $d=(Get-DnsClientServerAddress -InterfaceIndex $i -AddressFamily IPv4).ServerAddresses -join ','; " +
            "$dhcp=(Get-NetIPInterface -InterfaceIndex $i -AddressFamily IPv4).Dhcp; \"$i|$dhcp|$d\" }", 60);
        var servers = string.Join(",", choice.Servers.Select(Proc.Quote));
        await Proc.PowerShellAsync("Get-NetAdapter | Where-Object Status -eq 'Up' | ForEach-Object { Set-DnsClientServerAddress -InterfaceIndex $_.ifIndex -ServerAddresses @(" + servers + ") }", 60);
        rec.Say($"  DNS postavljen na: {string.Join(", ", choice.Servers)}");
        foreach (var line in before.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var p = line.Split('|');
            if (p.Length < 3) continue;
            // Ako su DNS adrese bile automatske (prazne ili s DHCP-a bez ručnih), vrati na automatski.
            if (string.IsNullOrWhiteSpace(p[2]))
                rec.UndoPowerShell($"Set-DnsClientServerAddress -InterfaceIndex {p[0]} -ResetServerAddresses");
            else
                rec.UndoPowerShell($"Set-DnsClientServerAddress -InterfaceIndex {p[0]} -ServerAddresses @({string.Join(",", p[2].Split(',').Select(Proc.Quote))})");
        }
        await Proc.CmdAsync("ipconfig /flushdns", 30);
    }

    public static async Task RemoveOneDriveAsync(Recorder rec)
    {
        await Proc.CmdAsync("taskkill /f /im OneDrive.exe", 30);
        var setup = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"System32\OneDriveSetup.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"SysWOW64\OneDriveSetup.exe")
        }.FirstOrDefault(File.Exists);
        if (setup != null) await Proc.RunAsync(setup, "/uninstall", 600);
        else await Proc.CmdAsync("winget uninstall --id Microsoft.OneDrive -e --silent --accept-source-agreements", 900);
        rec.Say("  OneDrive je deinstaliran. Datoteke u mapi OneDrive ostaju na računalu.");
        rec.UndoCommand("winget install --id Microsoft.OneDrive -e --silent --accept-package-agreements --accept-source-agreements");
    }

    private static readonly HashSet<string> Eea = new(StringComparer.OrdinalIgnoreCase)
    {
        "AT","BE","BG","HR","CY","CZ","DK","EE","FI","FR","DE","GR","HU","IE","IT","LV","LT","LU","MT","NL","PL","PT","RO","SK","SI","ES","SE","IS","LI","NO"
    };

    public static string RegionCode() => Reg.Get(@"HKCU\Control Panel\International\Geo", "Name") as string;
    public static bool IsEeaRegion() => RegionCode() is { } c && Eea.Contains(c);

    public static async Task RegionEuAsync(Recorder rec)
    {
        if (IsEeaRegion()) { rec.Say($"  Regija je već u EU ({RegionCode()})."); return; }
        var before = (await Proc.PowerShellAsync("(Get-WinHomeLocation).GeoId", 30)).Output.Trim();
        await Proc.PowerShellAsync("Set-WinHomeLocation -GeoId 108", 30);
        if (int.TryParse(before, out var geo)) rec.UndoPowerShell($"Set-WinHomeLocation -GeoId {geo}");
        rec.Say("  Regija Windowsa postavljena je na Hrvatsku. Potpuno stupa na snagu nakon odjave.");
    }

    public static string EdgeExe()
    {
        foreach (var pf in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) })
        {
            var p = Path.Combine(pf, @"Microsoft\Edge\Application\msedge.exe");
            if (System.IO.File.Exists(p)) return p;
        }
        return null;
    }

    public static async Task UninstallEdgeAsync(Recorder rec)
    {
        if (EdgeExe() == null) { rec.Say("  Microsoft Edge nije instaliran."); return; }
        if (!IsEeaRegion()) await RegionEuAsync(rec);
        rec.SetValue(@"HKLM\SOFTWARE\WOW6432Node\Microsoft\EdgeUpdateDev", "AllowUninstall", RegistryValueKind.DWord, 1);
        rec.Say("  Zatvaram Edge i deinstaliram ga…");
        var r = await Proc.PowerShellAsync(
            "Get-Process msedge -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue; " +
            "$s = Get-ChildItem \"${env:ProgramFiles(x86)}\\Microsoft\\Edge\\Application\\*\\Installer\\setup.exe\", \"$env:ProgramFiles\\Microsoft\\Edge\\Application\\*\\Installer\\setup.exe\" -ErrorAction SilentlyContinue | Sort-Object FullName | Select-Object -Last 1; " +
            "if (-not $s) { 'NOSETUP'; return }; " +
            "Start-Process -FilePath $s.FullName -ArgumentList '--uninstall','--system-level','--verbose-logging','--force-uninstall' -Wait; " +
            "Remove-Item \"$env:PUBLIC\\Desktop\\Microsoft Edge.lnk\", \"$env:USERPROFILE\\Desktop\\Microsoft Edge.lnk\", \"$env:ProgramData\\Microsoft\\Windows\\Start Menu\\Programs\\Microsoft Edge.lnk\" -Force -ErrorAction SilentlyContinue; 'DONE'", 900);
        if (r.Output.Contains("NOSETUP")) throw new Exception("Edgeov program za deinstalaciju nije pronađen.");
        await Task.Delay(3000);
        if (EdgeExe() != null)
            throw new Exception("Windows nije dopustio deinstalaciju Edgea. Odjavite se i ponovno prijavite (da se primijeni regija EU) pa pokušajte ponovno.");
        rec.Say("  ✓ Microsoft Edge je deinstaliran. WebView2 je ostao.");
        rec.UndoCommand("winget install -e --id Microsoft.Edge --silent --accept-package-agreements --accept-source-agreements");
        rec.AddUndo(new UndoStep { Type = "Note", Note = "Edge se vraća ponovnom instalacijom (winget ili microsoft.com/edge)." });
    }

    private const string WuAu = @"HKLM\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate\AU";
    private static readonly string[] WuTasks =
    {
        "\\Microsoft\\Windows\\WindowsUpdate\\Scheduled Start",
        "\\Microsoft\\Windows\\UpdateOrchestrator\\Schedule Scan",
        "\\Microsoft\\Windows\\UpdateOrchestrator\\Schedule Scan Static Task",
        "\\Microsoft\\Windows\\UpdateOrchestrator\\Reboot"
    };

    /// <summary>Windows Update: off = potpuno isključen, notify = samo obavijesti, on = zadano.</summary>
    public static async Task WindowsUpdateAsync(string mode, Recorder rec)
    {
        const string medic = @"HKLM\SYSTEM\CurrentControlSet\Services\WaaSMedicSvc";
        switch (mode)
        {
            case "off":
                rec.SetValue(WuAu, "NoAutoUpdate", RegistryValueKind.DWord, 1);
                rec.DeleteValue(WuAu, "AUOptions");
                await Services.SetStartupAsync("wuauserv", "Disabled", rec);
                await Services.SetStartupAsync("UsoSvc", "Disabled", rec);
                // Servis koji "popravlja" Windows Update (ponovno ga uključuje). Windows ga štiti, pa ovo ne uspije uvijek.
                try { rec.SetValue(medic, "Start", RegistryValueKind.DWord, 4); }
                catch (Exception) { rec.Say("  ⚠ WaaSMedicSvc je zaštićen; Windows ga može povremeno ponovno uključiti (Čuvar postavki to javlja)."); }
                foreach (var t in WuTasks) await Tasks.DisableAsync(t, rec);
                rec.Say("  Windows Update je potpuno isključen. Napomena: tako se ne preuzimaju ni nove definicije za Defender.");
                break;
            case "notify":
                rec.SetValue(WuAu, "NoAutoUpdate", RegistryValueKind.DWord, 0);
                rec.SetValue(WuAu, "AUOptions", RegistryValueKind.DWord, 2);
                await Services.SetStartupAsync("wuauserv", "Manual", rec);
                await Services.SetStartupAsync("UsoSvc", "AutomaticDelayed", rec);
                try { rec.SetValue(medic, "Start", RegistryValueKind.DWord, 3); } catch { }
                rec.Say("  Windows Update samo javlja da postoje ažuriranja; preuzimate ih kad vi želite (Postavke → Windows Update).");
                break;
            default: // on
                rec.DeleteValue(WuAu, "NoAutoUpdate");
                rec.DeleteValue(WuAu, "AUOptions");
                await Services.SetStartupAsync("wuauserv", "Manual", rec);
                await Services.SetStartupAsync("UsoSvc", "AutomaticDelayed", rec);
                try { rec.SetValue(medic, "Start", RegistryValueKind.DWord, 3); } catch { }
                foreach (var t in WuTasks)
                {
                    var i = t.LastIndexOf('\\');
                    await Proc.PowerShellAsync($"Get-ScheduledTask -TaskPath {Proc.Quote(t[..(i + 1)])} -TaskName {Proc.Quote(t[(i + 1)..])} -ErrorAction SilentlyContinue | Enable-ScheduledTask | Out-Null", 60);
                }
                await Proc.CmdAsync("net start wuauserv", 60);
                rec.Say("  Windows Update je ponovno uključen.");
                break;
        }
    }

    public static async Task CleanTempAsync(Recorder rec)
    {
        long freed = 0;
        foreach (var dir in new[] { Path.GetTempPath(), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp") })
        {
            try
            {
                foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                {
                    try { var len = new FileInfo(f).Length; File.Delete(f); freed += len; } catch { }
                }
                foreach (var d in Directory.EnumerateDirectories(dir))
                {
                    try { Directory.Delete(d, true); } catch { }
                }
            }
            catch { }
        }
        await Proc.CmdAsync("cleanmgr /autoclean", 900);
        rec.Say($"  Oslobođeno: {Text.Size(freed)}");
    }

    public static async Task InstallGuardAsync(Recorder rec)
    {
        var exe = Paths.ExePath;
        var xml = $@"<?xml version=""1.0"" encoding=""UTF-16""?>
<Task version=""1.2"" xmlns=""http://schemas.microsoft.com/windows/2004/02/mit/task"">
  <Triggers>
    <LogonTrigger><Enabled>true</Enabled><Delay>PT2M</Delay></LogonTrigger>
  </Triggers>
  <Principals><Principal id=""Author""><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>
  <Settings><MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy><DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries><ExecutionTimeLimit>PT10M</ExecutionTimeLimit></Settings>
  <Actions Context=""Author""><Exec><Command>""{System.Security.SecurityElement.Escape(exe)}""</Command><Arguments>--guard</Arguments></Exec></Actions>
</Task>";
        var file = Path.Combine(Paths.Data, "guard-task.xml");
        File.WriteAllText(file, xml, System.Text.Encoding.Unicode);
        var r = await Proc.CmdAsync($"schtasks /Create /TN \"cleanWe\\Guard\" /XML \"{file}\" /F", 60);
        rec.Say(r.Ok ? "  Čuvar postavki je uključen." : "  ⚠ Čuvar postavki nije uključen: " + r.Output.Trim());
        rec.UndoCommand("schtasks /Delete /TN \"cleanWe\\Guard\" /F");
    }
}
