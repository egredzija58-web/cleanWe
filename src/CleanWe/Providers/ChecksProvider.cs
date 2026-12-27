using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Management;
using CleanWe.Core;

namespace CleanWe.Providers;

/// <summary>Mjerenje i pametne preporuke. Ništa ne mijenja sam, osim spremanja mjerenja.</summary>
public sealed class ChecksProvider : ICategoryProvider
{
    public string Id => "check";
    public string Name => "Provjera sustava";
    public string Group => "Sustav";
    public string Icon => "M3 12h4l3-8 4 16 3-8h4";
    public string Description => "Analiza performansi s ocjenom i preporukama po učinku, mjerenje prije i poslije promjena te provjere hardvera. Ništa se ne mijenja samo od sebe.";

    public async Task<List<ItemModel>> LoadAsync()
    {
        var items = new List<ItemModel>();
        try { items.Add(await PerfAnalyzer.AnalyzeAsync()); } catch (Exception ex) { Log.Error("PerfAnalyzer", ex); }
        var snap = await Task.Run(Measure);
        var b = AppSettings.Current.Baseline;
        var benchFacts = new List<string[]>
        {
            new[] { "Sada: pokretanje", snap.BootSeconds > 0 ? $"{snap.BootSeconds:0.#} s" : "nepoznato" },
            new[] { "Sada: RAM u upotrebi", $"{snap.RamUsedGb:0.0} GB" },
            new[] { "Sada: procesi", snap.Processes.ToString() }
        };
        if (b != null)
        {
            benchFacts.Add(new[] { "Prije (" + Text.Date(b.When) + ")", $"{b.BootSeconds:0.#} s · {b.RamUsedGb:0.0} GB · {b.Processes} procesa" });
            if (b.BootSeconds > 0 && snap.BootSeconds > 0)
                benchFacts.Add(new[] { "Razlika pokretanja", $"{snap.BootSeconds - b.BootSeconds:+0.#;-0.#;0} s" });
        }
        items.Add(new ItemModel
        {
            Id = "bench", Title = "Izmjeri prije i poslije", Sub = "Vrijeme pokretanja, RAM, pozadinski procesi", Badge = b == null ? "Preporučeno" : "Spremljeno " + Text.Date(b.When), Tone = "ok", Rec = b == null,
            What = "Označite i kliknite Primijeni da cleanWe zapamti trenutno stanje: vrijeme zadnjeg pokretanja sustava (iz Windowsovog dnevnika događaja), zauzeće RAM-a i broj procesa. Nakon promjena i ponovnog pokretanja ovdje vidite stvarnu razliku.",
            Facts = benchFacts,
            Tech = new() { "Event Log: Microsoft-Windows-Diagnostics-Performance/Operational, ID 100", "Win32_OperatingSystem: FreePhysicalMemory" },
            Tag = snap
        });

        items.AddRange(await Task.Run(() =>
        {
            var list = new List<ItemModel>();
            try { list.Add(RamCheck()); } catch (Exception ex) { Log.Error("RamCheck", ex); }
            try { list.Add(DiskCheck()); } catch (Exception ex) { Log.Error("DiskCheck", ex); }
            try { list.Add(DriverAgeCheck()); } catch (Exception ex) { Log.Error("DriverAge", ex); }
            return list.Where(i => i != null).ToList();
        }));
        try { items.Add(await PowerCheckAsync()); } catch (Exception ex) { Log.Error("PowerCheck", ex); }
        return items;
    }

    public static BenchSnapshot Measure()
    {
        var s = new BenchSnapshot { When = DateTime.Now, Processes = Process.GetProcesses().Length };
        try
        {
            using var q = new ManagementObjectSearcher("SELECT TotalVisibleMemorySize, FreePhysicalMemory FROM Win32_OperatingSystem");
            foreach (ManagementObject o in q.Get())
                s.RamUsedGb = (Convert.ToDouble(o["TotalVisibleMemorySize"]) - Convert.ToDouble(o["FreePhysicalMemory"])) / 1024 / 1024;
        }
        catch { }
        try
        {
            var query = new EventLogQuery("Microsoft-Windows-Diagnostics-Performance/Operational", PathType.LogName, "*[System[(EventID=100)]]") { ReverseDirection = true };
            using var reader = new EventLogReader(query);
            using var ev = reader.ReadEvent();
            if (ev != null && ev.Properties.Count > 5)
            {
                // Svojstvo BootTime (ms) je 6. po redu u događaju 100.
                s.BootSeconds = Convert.ToDouble(ev.Properties[5].Value) / 1000.0;
            }
        }
        catch { }
        return s;
    }

    private static ItemModel RamCheck()
    {
        uint speed = 0, configured = 0; long total = 0; int sticks = 0;
        using var q = new ManagementObjectSearcher("SELECT Speed, ConfiguredClockSpeed, Capacity FROM Win32_PhysicalMemory");
        foreach (ManagementObject o in q.Get())
        {
            sticks++;
            speed = Math.Max(speed, o["Speed"] is uint a ? a : 0);
            var c = o["ConfiguredClockSpeed"] is uint b ? b : 0;
            configured = configured == 0 ? c : Math.Min(configured, c);
            total += o["Capacity"] is ulong cap ? (long)cap : 0;
        }
        var slow = configured > 0 && speed > 0 && configured + 50 < speed;
        return new ItemModel
        {
            Id = "ramxmp", Title = "Brzina RAM-a", InfoOnly = true,
            Sub = slow ? $"RAM radi na {configured} MT/s, a podržava {speed} MT/s" : $"{Text.Size(total)} · {configured} MT/s",
            Badge = slow ? "Preporuka" : "U redu", Tone = slow ? "warn" : "ok",
            What = slow
                ? "Memorija radi sporije od svoje nazivne brzine jer u BIOS-u nije uključen XMP (Intel) ili EXPO (AMD) profil. Uključivanje u BIOS-u često donosi više performansi od svih tweakova zajedno. cleanWe to ne može promijeniti sam: pri pokretanju računala uđite u BIOS (obično tipka Del ili F2) i uključite XMP/EXPO."
                : "Memorija radi na nazivnoj brzini.",
            Facts = new() { new[] { "Trenutno", $"{configured} MT/s" }, new[] { "Nazivno", $"{speed} MT/s" }, new[] { "Ukupno", Text.Size(total) }, new[] { "Moduli", sticks.ToString() } },
            Tech = new() { "Win32_PhysicalMemory: ConfiguredClockSpeed / Speed" }
        };
    }

    private static ItemModel DiskCheck()
    {
        var facts = new List<string[]>();
        var worst = "Healthy";
        using var q = new ManagementObjectSearcher(@"root\Microsoft\Windows\Storage", "SELECT FriendlyName, MediaType, HealthStatus, Size FROM MSFT_PhysicalDisk");
        foreach (ManagementObject o in q.Get())
        {
            var health = Convert.ToInt32(o["HealthStatus"]) switch { 0 => "Dobro", 1 => "Upozorenje", 2 => "Loše", _ => "Nepoznato" };
            if (health != "Dobro") worst = health;
            var media = Convert.ToInt32(o["MediaType"]) switch { 3 => "HDD", 4 => "SSD", 5 => "SCM", _ => "Disk" };
            facts.Add(new[] { $"{o["FriendlyName"]}", $"{media} · {Text.Size(Convert.ToInt64(o["Size"]))} · {health}" });
        }
        var ok = worst == "Healthy";
        return new ItemModel
        {
            Id = "disk", Title = "Zdravlje diska", Sub = ok ? "Svi diskovi su u dobrom stanju" : "Jedan ili više diskova javlja problem", InfoOnly = true,
            Badge = ok ? "U redu" : worst, Tone = ok ? "ok" : "bad",
            What = ok ? "Windows ne javlja probleme ni na jednom disku." : "Disk javlja upozorenje o zdravlju. Što prije napravite sigurnosnu kopiju važnih podataka.",
            Facts = facts, Tech = new() { "MSFT_PhysicalDisk: HealthStatus" }
        };
    }

    private static ItemModel DriverAgeCheck()
    {
        var old = new List<string[]>();
        using var q = new ManagementObjectSearcher("SELECT DeviceName, DeviceClass, DriverDate, DriverProviderName FROM Win32_PnPSignedDriver WHERE DeviceClass='DISPLAY' OR DeviceClass='SYSTEM'");
        foreach (ManagementObject o in q.Get())
        {
            if (o["DriverDate"] is not string dd) continue;
            DateTime date;
            try { date = ManagementDateTimeConverter.ToDateTime(dd); } catch { continue; }
            var prov = o["DriverProviderName"] as string ?? "";
            var cls = o["DeviceClass"] as string;
            var generic = prov.Equals("Microsoft", StringComparison.OrdinalIgnoreCase) && cls == "DISPLAY";
            if (generic) old.Add(new[] { "Grafika", $"{o["DeviceName"]} (generički driver)" });
            else if (cls == "DISPLAY" && date < DateTime.Now.AddYears(-2)) old.Add(new[] { "Grafika", $"{o["DeviceName"]} · {Text.Date(date)}" });
        }
        return new ItemModel
        {
            Id = "drvage", Title = "Driveri za grafiku", InfoOnly = true,
            Sub = old.Count == 0 ? "Driveri za grafiku su noviji od 2 godine" : $"Pronađeno: {old.Count} — preporučujemo novije",
            Badge = old.Count == 0 ? "U redu" : "Preporuka", Tone = old.Count == 0 ? "ok" : "warn",
            What = "Driver za grafičku karticu ima velik utjecaj na performanse. Ako je star ili generički, potražite noviji u kartici Driveri.",
            Facts = old.Count == 0 ? new() { new[] { "Stanje", "U redu" } } : old,
            Tech = new() { "Win32_PnPSignedDriver: DriverDate, DriverProviderName" }
        };
    }

    private static async Task<ItemModel> PowerCheckAsync()
    {
        var r = await Proc.CmdAsync("powercfg /getactivescheme", 30);
        var name = System.Text.RegularExpressions.Regex.Match(r.Output, @"\((.+)\)").Groups[1].Value;
        var guid = System.Text.RegularExpressions.Regex.Match(r.Output, @"[0-9a-f\-]{36}").Value;
        bool laptop;
        try { using var b = new ManagementObjectSearcher("SELECT * FROM Win32_Battery"); laptop = b.Get().Count > 0; } catch { laptop = false; }
        var saver = guid == "a1841308-3541-4fab-bc81-f71556f20b4a";
        var warn = !laptop && saver;
        return new ItemModel
        {
            Id = "powerchk", Title = "Plan napajanja", InfoOnly = true, Sub = $"Trenutno: {name}{(laptop ? " · laptop" : " · stolno računalo")}",
            Badge = warn ? "Preporuka" : "U redu", Tone = warn ? "warn" : "ok",
            What = warn ? "Na stolnom računalu je uključen plan za uštedu energije, koji usporava procesor. Preporučujemo plan „Visoke performanse” (kartica Performanse)." : "Plan napajanja odgovara ovom računalu.",
            Facts = new() { new[] { "Trenutno", name }, new[] { "Vrsta računala", laptop ? "Laptop" : "Stolno računalo" } },
            Tech = new() { "powercfg /getactivescheme" }
        };
    }

    public Task ApplyAsync(ItemModel item, ChoiceModel choice, Recorder rec)
    {
        if (item.Id == "bench")
        {
            AppSettings.Current.Baseline = Measure();
            AppSettings.Save();
            rec.Say("  Mjerenje je spremljeno. Nakon promjena i ponovnog pokretanja otvorite Provjeru sustava za usporedbu.");
            rec.NotReversible("Mjerenje se samo sprema, ništa se ne mijenja.");
        }
        return Task.CompletedTask;
    }
}
