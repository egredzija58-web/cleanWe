using System.Diagnostics;
using System.Management;
using CleanWe.Core;

namespace CleanWe.Providers;

/// <summary>
/// Analiza performansi: mjeri hardver i postavke, izračunava ocjenu (0–100) i slaže preporuke po učinku.
/// Preporuke koje cleanWe može sam primijeniti vezane su uz stavke iz tweaks.json (tipka „Označi preporučene promjene”).
/// </summary>
public static class PerfAnalyzer
{
    public sealed class Rec
    {
        public string Title, Why;
        public int Gain;            // 3 = velik, 2 = srednji, 1 = mali učinak
        public int Penalty;         // koliko ruši ocjenu
        public string[] Ids = Array.Empty<string>();
        public bool Manual, Risky;
    }

    public sealed class Report
    {
        public int Score;
        public List<Rec> Recs = new();
        public List<string[]> Facts = new();
        public string Summary;
        public IEnumerable<string> AutoIds => Recs.Where(r => !r.Manual && !r.Risky).SelectMany(r => r.Ids).Distinct();
    }

    public static async Task<ItemModel> AnalyzeAsync()
    {
        var r = await Task.Run(Collect);
        var startupCount = 0;
        try { startupCount = (await new StartupProvider().LoadAsync()).Count(i => i.Status == "Aktivno"); } catch { }
        string diskType = "nepoznato", diskBus = "";
        try
        {
            var d = await Proc.PowerShellAsync("$p = Get-Partition -DriveLetter $env:SystemDrive[0] | Get-Disk | Get-PhysicalDisk; $p.MediaType.ToString() + '|' + $p.BusType.ToString()", 60);
            var parts = d.Output.Trim().Split('|');
            if (parts.Length == 2) { diskType = parts[0]; diskBus = parts[1]; }
        }
        catch { }
        var report = Evaluate(r, startupCount, diskType, diskBus);

        var label = report.Score >= 85 ? "Odlično" : report.Score >= 70 ? "Dobro" : report.Score >= 50 ? "Osrednje" : "Slabo";
        var auto = report.AutoIds.ToList();
        return new ItemModel
        {
            Id = "perfscore", Title = "Analiza performansi", InfoOnly = true,
            Sub = $"Ocjena {report.Score}/100 · {report.Recs.Count} preporuka",
            Status = $"{report.Score}/100", StatusTone = report.Score >= 85 ? "ok" : report.Score >= 60 ? "warn" : "bad",
            StatusDetail = $"{label} — ocjena {report.Score} od 100.",
            Badge = label, Tone = report.Score >= 85 ? "ok" : report.Score >= 60 ? "warn" : "bad",
            What = report.Summary + (report.Recs.Count == 0
                ? " Nisu pronađene promjene koje bi primjetno ubrzale ovo računalo."
                : $" Ispod su preporuke poredane od najvećeg učinka. Tipkom ispod cleanWe označi {auto.Count} {Text.PromjenuAcc(auto.Count)} koje može sam napraviti; zatim ih pregledajte (broj uz kategoriju lijevo) i kliknite Primijeni. Preporuke s oznakom „Ručno” traže vašu radnju (BIOS, hardver), a rizične se ne označavaju same."),
            Facts = report.Facts,
            HistoryLabel = "Preporuke (od najvećeg učinka)",
            History = report.Recs.Select(x => new HistoryModel
            {
                Title = x.Title, Detail = x.Why,
                Status = x.Manual ? "Ručno" : x.Risky ? "Rizično" : x.Gain == 3 ? "Velik učinak" : x.Gain == 2 ? "Srednji učinak" : "Mali učinak",
                Tone = x.Manual ? "info" : x.Risky ? "bad" : x.Gain == 3 ? "ok" : x.Gain == 2 ? "warn" : "neutral"
            }).ToList(),
            ActionLabel = auto.Count > 0 ? $"Označi preporučene promjene ({auto.Count})" : null,
            Tech = new() { "Win32_Processor, Win32_PhysicalMemory, Get-PhysicalDisk, Win32_VideoController, Win32_DeviceGuard", "powercfg /getactivescheme" },
            Tag = auto
        };
    }

    private sealed class Raw
    {
        public string Cpu; public int Cores, Threads, MaxMhz, CurMhz, Load;
        public double RamGb, RamUsedPct; public uint RamSpeed, RamConfigured; public int Sticks;
        public List<string> Gpus = new(); public bool GenericGpu, DiscreteGpu;
        public double FreePct, FreeGb; public long HiberSize;
        public bool Laptop, OnBattery; public string PowerName, PowerGuid;
        public int Processes; public bool Hvci, Vbs;
        public bool GameDvr, GameMode, Hags, Transparency, DiagTrack;
        public bool StartupDelay, EdgeBackground, DeliveryP2P, SearchIndex, PrioDefault;
    }

    private static Raw Collect()
    {
        var r = new Raw { Processes = Process.GetProcesses().Length };
        T(() =>
        {
            using var q = new ManagementObjectSearcher("SELECT Name, NumberOfCores, NumberOfLogicalProcessors, MaxClockSpeed, CurrentClockSpeed, LoadPercentage FROM Win32_Processor");
            foreach (ManagementObject o in q.Get())
            {
                r.Cpu = (o["Name"] as string)?.Trim();
                r.Cores += Convert.ToInt32(o["NumberOfCores"]); r.Threads += Convert.ToInt32(o["NumberOfLogicalProcessors"]);
                r.MaxMhz = Convert.ToInt32(o["MaxClockSpeed"]); r.CurMhz = Convert.ToInt32(o["CurrentClockSpeed"]);
                r.Load = o["LoadPercentage"] == null ? 0 : Convert.ToInt32(o["LoadPercentage"]);
            }
        });
        T(() =>
        {
            using var q = new ManagementObjectSearcher("SELECT Speed, ConfiguredClockSpeed FROM Win32_PhysicalMemory");
            foreach (ManagementObject o in q.Get())
            {
                r.Sticks++;
                r.RamSpeed = Math.Max(r.RamSpeed, o["Speed"] is uint a ? a : 0);
                var c = o["ConfiguredClockSpeed"] is uint b ? b : 0;
                r.RamConfigured = r.RamConfigured == 0 ? c : Math.Min(r.RamConfigured, c);
            }
            using var os = new ManagementObjectSearcher("SELECT TotalVisibleMemorySize, FreePhysicalMemory FROM Win32_OperatingSystem");
            foreach (ManagementObject o in os.Get())
            {
                var total = Convert.ToDouble(o["TotalVisibleMemorySize"]); var free = Convert.ToDouble(o["FreePhysicalMemory"]);
                r.RamGb = total / 1024 / 1024; r.RamUsedPct = total > 0 ? (total - free) / total * 100 : 0;
            }
        });
        T(() =>
        {
            using var q = new ManagementObjectSearcher("SELECT Name, PNPDeviceID FROM Win32_VideoController");
            foreach (ManagementObject o in q.Get())
            {
                var n = o["Name"] as string ?? "";
                r.Gpus.Add(n);
                if (n.Contains("Basic Display", StringComparison.OrdinalIgnoreCase) || n.Contains("Basic Render", StringComparison.OrdinalIgnoreCase)) r.GenericGpu = true;
                var id = o["PNPDeviceID"] as string ?? "";
                if (id.Contains("VEN_10DE") || id.Contains("VEN_1002") || n.Contains("Arc", StringComparison.OrdinalIgnoreCase)) r.DiscreteGpu = true;
            }
        });
        T(() =>
        {
            var d = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory)!);
            r.FreeGb = d.AvailableFreeSpace / 1024.0 / 1024 / 1024; r.FreePct = d.TotalSize > 0 ? 100.0 * d.AvailableFreeSpace / d.TotalSize : 100;
            var h = Path.Combine(Path.GetPathRoot(Environment.SystemDirectory)!, "hiberfil.sys");
            if (File.Exists(h)) r.HiberSize = new FileInfo(h).Length;
        });
        T(() =>
        {
            using var b = new ManagementObjectSearcher("SELECT BatteryStatus FROM Win32_Battery");
            foreach (ManagementObject o in b.Get()) { r.Laptop = true; r.OnBattery = Convert.ToInt32(o["BatteryStatus"]) == 1; }
        });
        T(() =>
        {
            using var q = new ManagementObjectSearcher(@"root\Microsoft\Windows\DeviceGuard", "SELECT VirtualizationBasedSecurityStatus, SecurityServicesRunning FROM Win32_DeviceGuard");
            foreach (ManagementObject o in q.Get())
            {
                r.Vbs = Convert.ToInt32(o["VirtualizationBasedSecurityStatus"]) == 2;
                r.Hvci = (o["SecurityServicesRunning"] as uint[] ?? Array.Empty<uint>()).Contains(2u);
            }
        });
        T(() =>
        {
            var pc = Proc.CmdAsync("powercfg /getactivescheme", 30).GetAwaiter().GetResult().Output;
            r.PowerGuid = System.Text.RegularExpressions.Regex.Match(pc, @"[0-9a-f\-]{36}").Value;
            r.PowerName = System.Text.RegularExpressions.Regex.Match(pc, @"\((.+)\)").Groups[1].Value;
        });
        r.GameDvr = !(Reg.Get(@"HKCU\System\GameConfigStore", "GameDVR_Enabled") is int g && g == 0);
        r.GameMode = !(Reg.Get(@"HKCU\Software\Microsoft\GameBar", "AutoGameModeEnabled") is int gm && gm == 0);
        r.Hags = Reg.Get(@"HKLM\SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "HwSchMode") is int hs && hs == 2;
        r.Transparency = !(Reg.Get(@"HKCU\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "EnableTransparency") is int tr && tr == 0);
        r.DiagTrack = Reg.Get(@"HKLM\SYSTEM\CurrentControlSet\Services\DiagTrack", "Start") is int ds && ds != 4;
        r.StartupDelay = !(Reg.Get(@"HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\Serialize", "StartupDelayInMSec") is int sd && sd == 0);
        r.EdgeBackground = Specials.EdgeExe() != null && !(Reg.Get(@"HKLM\SOFTWARE\Policies\Microsoft\Edge", "BackgroundModeEnabled") is int eb && eb == 0);
        r.DeliveryP2P = !(Reg.Get(@"HKLM\SOFTWARE\Policies\Microsoft\Windows\DeliveryOptimization", "DODownloadMode") is int dm && dm == 0);
        r.SearchIndex = Reg.Get(@"HKLM\SYSTEM\CurrentControlSet\Services\WSearch", "Start") is int ws && ws != 4;
        r.PrioDefault = !(Reg.Get(@"HKLM\SYSTEM\CurrentControlSet\Control\PriorityControl", "Win32PrioritySeparation") is int ps && ps == 38);
        return r;
    }

    private static void T(Action a) { try { a(); } catch (Exception ex) { Log.Error("PerfAnalyzer", ex); } }

    private static Report Evaluate(Raw r, int startup, string diskType, string diskBus)
    {
        var rep = new Report();
        void Add(string title, string why, int gain, int penalty, string[] ids = null, bool manual = false, bool risky = false)
            => rep.Recs.Add(new Rec { Title = title, Why = why, Gain = gain, Penalty = penalty, Ids = ids ?? Array.Empty<string>(), Manual = manual, Risky = risky });

        var weak = r.RamGb < 7.5 || r.Threads < 4;
        var hdd = diskType.Equals("HDD", StringComparison.OrdinalIgnoreCase);

        if (hdd) Add("Zamijenite sistemski disk SSD-om", "Windows je na klasičnom tvrdom disku (HDD). SSD je najveće pojedinačno ubrzanje: pokretanje i otvaranje programa postaju i do 5× brži.", 3, 25, manual: true);
        if (r.GenericGpu) Add("Instalirajte driver za grafičku karticu", "Grafika radi na osnovnom Microsoftovom driveru (bez ubrzanja). Otvorite kategoriju Driveri.", 3, 15, manual: true);
        if (r.RamConfigured > 0 && r.RamSpeed > 0 && r.RamConfigured + 50 < r.RamSpeed)
            Add("Uključite XMP/EXPO u BIOS-u", $"RAM radi na {r.RamConfigured} MT/s, a podržava {r.RamSpeed} MT/s. U BIOS-u (tipka Del/F2 pri pokretanju) uključite XMP (Intel) ili EXPO (AMD).", 3, 12, manual: true);
        if (r.Sticks == 1 && r.RamGb >= 3.5)
            Add("Dodajte drugi RAM modul (dual-channel)", "Ugrađen je samo jedan modul memorije, pa radi u jednokanalnom načinu. Drugi jednaki modul udvostručuje propusnost memorije (osobito za integriranu grafiku i igre).", 2, 8, manual: true);
        if (r.FreePct < 15)
            Add("Oslobodite prostor na disku C:", $"Slobodno je samo {r.FreeGb:0.#} GB ({r.FreePct:0} %). Windows usporava kad disk ostane bez prostora.", 2, 10,
                r.HiberSize > 0 ? new[] { "temp", "hiber" } : new[] { "temp" });
        if (weak || r.RamUsedPct > 80)
            Add("Rasteretite sučelje i pozadinu", $"{(weak ? $"Računalo ima {r.RamGb:0.#} GB RAM-a i {r.Threads} dretvi" : $"RAM je zauzet {r.RamUsedPct:0} %")}. Isključivanje efekata, aplikacija u pozadini i nepotrebnih servisa oslobađa memoriju i procesor.", 2, 10,
                new[] { "notransp", "novfx", "noanim", "nosnap", "bgapps", "svc" });
        var saver = r.PowerGuid == "a1841308-3541-4fab-bc81-f71556f20b4a";
        var high = r.PowerGuid is "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c" or "e9a42b02-d5df-448d-aa00-03f14749eb61";
        if (!r.Laptop && !high)
            Add("Plan napajanja: Visoke performanse", $"Na stolnom računalu je uključen plan „{r.PowerName}”{(r.MaxMhz > 0 && r.CurMhz < r.MaxMhz * 0.6 ? $", a procesor trenutno radi na {r.CurMhz} od {r.MaxMhz} MHz" : "")}.", saver ? 2 : 1, saver ? 8 : 4, new[] { "power" });
        if (r.Laptop && saver)
            Add("Laptop je u načinu uštede energije", "Za veće performanse spojite punjač i u Postavkama Windowsa odaberite način napajanja „Najbolje performanse”.", 2, 5, manual: true);
        if (startup > 8)
            Add($"Smanjite broj programa pri pokretanju ({startup})", "Previše programa se pokreće s Windowsom. Otvorite kategoriju Pokretanje i isključite ili odgodite one koje ne trebate odmah.", 2, Math.Min(15, startup), manual: true);
        if (r.Processes > 180 && !rep.Recs.Any(x => x.Ids.Contains("svc")))
            Add("Manje procesa u pozadini", $"Trenutno radi {r.Processes} procesa. Servisi na ručno pokretanje i isključene aplikacije u pozadini smanjuju taj broj.", 1, 5, new[] { "svc", "bgapps" });
        if (r.GameDvr) Add("Isključite Game DVR", "Snimanje igara u pozadini može smanjiti broj sličica u sekundi.", 1, 3, new[] { "gamedvr" });
        if (!r.GameMode) Add("Uključite Game Mode", "Windows tijekom igre daje prednost igri i odgađa ažuriranja.", 1, 2, new[] { "gamemode" });
        if (!r.Hags && !r.GenericGpu && WinInfo.Build >= 19041 && r.DiscreteGpu)
            Add("Uključite hardversko GPU raspoređivanje", "Grafička kartica sama raspoređuje svoj posao: manje kašnjenje i ponekad više FPS-a. Treba ponovno pokretanje.", 1, 3, new[] { "hags" });
        if (r.EdgeBackground) Add("Edge ne radi u pozadini", "Edge se učitava s Windowsom i ostaje raditi kad ga zatvorite, pa troši RAM i procesor.", 1, 3, new[] { "edgebg" });
        if ((hdd || weak) && r.SearchIndex) Add("Isključite indeksiranje pretrage", $"{(hdd ? "Na HDD-u" : "Na slabijem računalu")} indeksiranje stalno opterećuje disk. Pretraga po sadržaju bit će sporija.", 2, 5, new[] { "searchidx", "lastaccess" });
        if (!hdd && r.StartupDelay) Add("Bez umjetne odgode pri pokretanju", "Na SSD-u Windows nepotrebno čeka desetak sekundi prije programa iz pokretanja.", 1, 2, new[] { "nostartdelay", "menudelay" });
        if (r.DiscreteGpu && r.PrioDefault) Add("Prednost igrama i programu u prvom planu", "Raspoređivač procesora i MMCSS daju više vremena programu u kojem radite i igrama.", 1, 2, new[] { "prio", "mmcss" });
        if (r.DeliveryP2P) Add("Ne dijelite ažuriranja s drugim računalima", "Optimizacija isporuke koristi vaš internet i disk za slanje ažuriranja drugima.", 1, 2, new[] { "deliveryopt" });
        if (r.DiagTrack) Add("Isključite telemetriju", "Servis za telemetriju radi u pozadini i povremeno troši disk, procesor i mrežu.", 1, 2, new[] { "telemetry" });
        if (r.Hvci && r.DiscreteGpu)
            Add("Isključite Memory Integrity (samo za igre)", "Zaštita jezgre (HVCI) u nekim igrama oduzima nekoliko posto performansi. Smanjuje sigurnost, zato se ne označava sama — po želji je označite u Performanse.", 2, 4, new[] { "memint" }, risky: true);

        rep.Recs = rep.Recs.OrderByDescending(x => x.Gain).ThenByDescending(x => x.Penalty).ToList();
        rep.Score = Math.Clamp(100 - rep.Recs.Sum(x => x.Penalty), 0, 100);

        var disk = diskBus.Equals("NVMe", StringComparison.OrdinalIgnoreCase) ? "NVMe SSD"
                 : diskType.Equals("SSD", StringComparison.OrdinalIgnoreCase) ? "SSD"
                 : diskType.Equals("HDD", StringComparison.OrdinalIgnoreCase) ? "HDD (klasični tvrdi disk)"
                 : "vrsta nije prepoznata (npr. virtualni disk)";
        rep.Summary = $"{r.Cpu ?? "Procesor"} ({r.Cores} jezgri / {r.Threads} dretvi), {r.RamGb:0.#} GB RAM-a, sistemski disk: {disk}.";
        rep.Facts = new()
        {
            new[] { "Procesor", $"{r.Cpu} · {r.Cores}/{r.Threads} · {r.CurMhz}/{r.MaxMhz} MHz · opterećenje {r.Load} %" },
            new[] { "RAM", $"{r.RamGb:0.#} GB · zauzeto {r.RamUsedPct:0} % · {r.Sticks} modul(a) · {r.RamConfigured}/{r.RamSpeed} MT/s" },
            new[] { "Sistemski disk", $"{disk}{(string.IsNullOrEmpty(diskBus) ? "" : " · " + diskBus)} · slobodno {r.FreeGb:0.#} GB ({r.FreePct:0} %)" },
            new[] { "Grafika", string.Join("; ", r.Gpus) },
            new[] { "Napajanje", $"{r.PowerName}{(r.Laptop ? (r.OnBattery ? " · laptop na bateriji" : " · laptop") : " · stolno računalo")}" },
            new[] { "Pokretanje / procesi", $"{startup} programa pri pokretanju · {r.Processes} procesa" },
            new[] { "Zaštita jezgre (VBS/HVCI)", r.Hvci ? "Uključena" : r.Vbs ? "VBS uključen, HVCI isključen" : "Isključena" },
            new[] { "Game Mode / GPU raspoređivanje", $"{(r.GameMode ? "uključen" : "isključen")} / {(r.Hags ? "uključeno" : "isključeno")}" }
        };
        return rep;
    }
}
