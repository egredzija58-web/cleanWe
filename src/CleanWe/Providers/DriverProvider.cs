using System.Management;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using CleanWe.Core;

namespace CleanWe.Providers;

public sealed class Device
{
    public string DeviceId { get; set; }
    public string Name { get; set; }
    public string Class { get; set; }
    public int ErrorCode { get; set; }
    public string[] HardwareIds { get; set; } = Array.Empty<string>();
    public string[] CompatibleIds { get; set; } = Array.Empty<string>();
    public string DriverVersion { get; set; }
    public DateTime? DriverDate { get; set; }
    public string DriverProvider { get; set; }
    public string InfName { get; set; }

    /// <summary>Najkorisniji ID za pretragu: VEN/DEV bez SUBSYS/REV (npr. PCI\VEN_10EC&DEV_8168).</summary>
    public string ShortId
    {
        get
        {
            var id = HardwareIds.FirstOrDefault() ?? DeviceId;
            var parts = id.Split('&');
            var keep = parts.TakeWhile(p => !p.StartsWith("SUBSYS_", StringComparison.OrdinalIgnoreCase) && !p.StartsWith("REV_", StringComparison.OrdinalIgnoreCase) && !p.StartsWith("CC_", StringComparison.OrdinalIgnoreCase));
            return string.Join("&", keep);
        }
    }

    public bool IsGeneric => (DriverProvider ?? "").Equals("Microsoft", StringComparison.OrdinalIgnoreCase)
                             && (Class is "Display" or "Net" or "MEDIA" or "Media" or "Bluetooth" or "AudioEndpoint" || (InfName ?? "").StartsWith("display.inf", StringComparison.OrdinalIgnoreCase));
}

public sealed class DriverHistoryEntry
{
    public string HardwareId { get; set; }
    public string DeviceName { get; set; }
    public string Version { get; set; }
    public string Title { get; set; }
    public string Folder { get; set; }
    public string Source { get; set; }
    public DateTime When { get; set; }
    public List<string> PublishedInfs { get; set; } = new();
    public string Status { get; set; } = "Instalirano"; // Instalirano | Vraćeno
}

public sealed class DriverHistory
{
    public List<DriverHistoryEntry> Entries { get; set; } = new();
    public static DriverHistory Load() => Json.Load<DriverHistory>(Paths.DriverHistoryFile);
    public void Save() => Json.Save(Paths.DriverHistoryFile, this);
}

public sealed class DriverOption
{
    public string Kind { get; set; } // catalog | local | cache
    public string Title { get; set; }
    public string Version { get; set; }
    public DateTime? Date { get; set; }
    public string Size { get; set; }
    public string UpdateId { get; set; }
    public string Folder { get; set; }
}

public sealed class DriverProvider : ICategoryProvider
{
    public string Id => "drivers";
    public string Name => "Driveri";
    public string Group => "Sustav";
    public string Icon => "M7 7h10v10H7zM10 3v4M14 3v4M10 17v4M14 17v4M3 10h4M3 14h4M17 10h4M17 14h4";
    public string Description => "Uređaji i njihovi hardware ID-jevi. cleanWe za odabrani uređaj pronađe više verzija drivera, sam ih preuzme i instalira te pamti što je instalirano. Ako novi driver ne radi, odaberete drugu verziju i kliknete Primijeni.";

    public Task<List<ItemModel>> LoadAsync() => Task.Run(() =>
    {
        var history = DriverHistory.Load();
        var devices = DeviceScanner.Scan();
        var showAll = AppSettings.Current.ShowAllDevices;
        var bus = new[] { "PCI\\", "USB\\", "HDAUDIO\\", "ACPI\\", "BTH", "HID\\", "INTELAUDIO\\", "DISPLAY\\" };

        return devices
            .Where(d => d.HardwareIds.Length > 0 && bus.Any(b => d.DeviceId.StartsWith(b, StringComparison.OrdinalIgnoreCase)))
            .Where(d => showAll || d.ErrorCode != 0 || d.IsGeneric || history.Entries.Any(h => d.HardwareIds.Contains(h.HardwareId, StringComparer.OrdinalIgnoreCase)))
            .OrderByDescending(d => d.ErrorCode != 0).ThenByDescending(d => d.IsGeneric).ThenBy(d => d.Name)
            .Select(d => ToItem(d, history)).ToList();
    });

    private static ItemModel ToItem(Device d, DriverHistory history)
    {
        var mine = history.Entries.Where(h => d.HardwareIds.Contains(h.HardwareId, StringComparer.OrdinalIgnoreCase)).OrderByDescending(h => h.When).ToList();
        string badge, tone, what;
        if (d.ErrorCode == 28) { badge = "Nema drivera"; tone = "bad"; what = "Uređaj nema instaliran driver i zato ne radi."; }
        else if (d.ErrorCode != 0) { badge = $"Greška (kod {d.ErrorCode})"; tone = "bad"; what = $"Windows javlja grešku za ovaj uređaj (kod {d.ErrorCode}). Najčešće pomaže instalacija ispravnog drivera."; }
        else if (d.IsGeneric) { badge = "Generički driver"; tone = "warn"; what = "Uređaj radi na općenitom Microsoftovom driveru. Proizvođačev driver obično donosi bolje performanse i sve funkcije."; }
        else if (mine.Count > 0 && mine[0].Status == "Instalirano") { badge = "Instalirao cleanWe"; tone = "info"; what = "Ovaj driver je instalirao cleanWe. Ako ne radi ispravno, odaberite drugu verziju desno, npr. prethodnu, i kliknite Primijeni."; }
        else { badge = "Radi ispravno"; tone = "ok"; what = "Uređaj ima ispravan driver. Možete ga označiti ako želite potražiti noviju ili drugu verziju."; }

        return new ItemModel
        {
            Id = "drv:" + d.DeviceId, Title = d.Name ?? d.ShortId, Sub = d.ShortId, Mono = true, Badge = badge, Tone = tone,
            Rec = d.ErrorCode != 0 || d.IsGeneric, What = what,
            Facts = new()
            {
                new[] { "Status", badge },
                new[] { "Klasa", d.Class ?? "—" },
                new[] { "Trenutni driver", d.DriverVersion != null ? $"{d.DriverVersion} · {d.DriverProvider}" : "—" },
                new[] { "Datum drivera", d.DriverDate.HasValue ? Text.Date(d.DriverDate.Value) : "—" }
            },
            TechLabel = "Hardware ID-jevi", Tech = d.HardwareIds.ToList(),
            ChoiceLabel = "Pronađene verzije drivera", LazyChoices = true,
            HistoryLabel = "Povijest instalacija",
            History = mine.Count == 0 ? null : mine.Select((h, i) => new HistoryModel
            {
                Title = h.Title ?? h.Version, Detail = $"{Text.Date(h.When)} · {h.Source}",
                Status = h.Status == "Vraćeno" ? "Vraćeno" : i == 0 ? "Trenutno" : "Prethodno", Tone = h.Status == "Vraćeno" ? "bad" : i == 0 ? "info" : "ok"
            }).ToList(),
            Tag = d
        };
    }

    public async Task<List<ChoiceModel>> LoadChoicesAsync(ItemModel item)
    {
        var d = (Device)item.Tag;
        var options = new List<DriverOption>();
        var history = DriverHistory.Load();

        // 1) Već preuzete / prethodno instalirane verzije (instalacija bez interneta)
        foreach (var h in history.Entries.Where(h => d.HardwareIds.Contains(h.HardwareId, StringComparer.OrdinalIgnoreCase) && Directory.Exists(h.Folder)).OrderByDescending(h => h.When))
            if (!options.Any(o => o.Folder == h.Folder))
                options.Add(new DriverOption { Kind = "cache", Title = h.Title, Version = h.Version, Date = h.When, Folder = h.Folder });

        // 2) Lokalna mapa
        var local = AppSettings.Current.LocalDriverFolder;
        if (!string.IsNullOrEmpty(local) && Directory.Exists(local))
            options.AddRange(await Task.Run(() => LocalDrivers.Find(local, d)));

        // 3) Microsoft Update Catalog
        if (AppSettings.Current.DriverSource != "local")
        {
            try { options.AddRange(await Catalog.SearchAsync(d)); }
            catch (Exception ex) { Log.Error("Catalog.Search", ex); }
        }

        var current = d.DriverVersion;
        var newest = options.Where(o => o.Kind == "catalog").OrderByDescending(o => ParseVer(o.Version)).FirstOrDefault();
        var lastBad = history.Entries.Where(h => d.HardwareIds.Contains(h.HardwareId, StringComparer.OrdinalIgnoreCase) && h.Status == "Vraćeno").Select(h => h.Version).ToHashSet();
        var prevOk = history.Entries.Where(h => d.HardwareIds.Contains(h.HardwareId, StringComparer.OrdinalIgnoreCase) && h.Status != "Vraćeno").OrderByDescending(h => h.When).Skip(1).FirstOrDefault();

        return options.Select((o, i) =>
        {
            string badge = null, tone = "info";
            if (o.Version != null && o.Version == current) { badge = "Trenutno"; tone = "info"; }
            else if (lastBad.Contains(o.Version)) { badge = "Problem"; tone = "bad"; }
            else if (prevOk != null && o.Version == prevOk.Version) { badge = "Druga opcija"; tone = "ok"; }
            else if (o == newest) { badge = "Najnovija"; tone = "ok"; }
            else if (o.Kind == "local") { badge = "Lokalno"; }
            var src = o.Kind switch { "cache" => "već preuzeto, instalacija bez interneta", "local" => "lokalna mapa", _ => "Update Catalog" };
            var sub = string.Join(" · ", new[] { o.Date.HasValue ? Text.Date(o.Date.Value) : null, o.Size, src }.Where(s => !string.IsNullOrEmpty(s)));
            return new ChoiceModel { Id = $"{o.Kind}:{i}", Label = o.Version != null ? $"{o.Version}" : o.Title, Sub = (o.Title != null && o.Version != null ? o.Title + " · " : "") + sub, Badge = badge, Tone = tone, Tag = o };
        }).Take(12).ToList();
    }

    /// <summary>Nakon pretrage označi ima li uređaj noviji driver od trenutnog.</summary>
    public static void UpdateStatus(ItemModel item, List<ChoiceModel> choices)
    {
        var d = (Device)item.Tag;
        var cur = ParseVer(d.DriverVersion);
        var best = choices.Where(c => c.Tag is DriverOption o && o.Kind != "cache")
            .OrderByDescending(c => ParseVer(((DriverOption)c.Tag).Version)).FirstOrDefault();
        if (best == null) { item.SetStatus("Nije pronađeno", "neutral", "Na Update Catalogu i u lokalnoj mapi nije pronađen driver za ovaj uređaj."); return; }
        var bv = ParseVer(((DriverOption)best.Tag).Version);
        if (d.DriverVersion == null || bv > cur)
        {
            item.SetStatus("Novija verzija", "ok", $"Dostupna je novija verzija drivera: {best.Label} (trenutno: {d.DriverVersion ?? "nema drivera"}).");
            item.DefaultChoice = best.Id;
            item.Rec = true;
        }
        else item.SetStatus("Najnovija", "neutral", $"Instalirana verzija {d.DriverVersion} je najnovija pronađena.");
    }

    public static Version ParseVer(string v) => Version.TryParse(Regex.Match(v ?? "", @"\d+(\.\d+){1,3}").Value, out var r) ? r : new Version(0, 0);

    public async Task ApplyAsync(ItemModel item, ChoiceModel choice, Recorder rec)
    {
        var d = (Device)item.Tag;
        if (choice?.Tag is not DriverOption opt) throw new Exception("Za ovaj uređaj nije pronađen nijedan driver. Odaberite uređaj i pričekajte da se popis verzija učita.");

        // 1) Nabavi datoteke drivera
        string folder = opt.Folder;
        if (opt.Kind == "catalog")
        {
            folder = Path.Combine(Paths.Drivers, Paths.Safe(d.ShortId), Paths.Safe(opt.Version ?? opt.UpdateId));
            if (!Directory.Exists(folder) || Directory.GetFiles(folder, "*.inf", SearchOption.AllDirectories).Length == 0)
                await Catalog.DownloadAsync(opt.UpdateId, folder, rec.Say);
        }
        if (folder == null || !Directory.Exists(folder)) throw new Exception("Mapa s driverom ne postoji.");

        // 2) Ako se instalira starija verzija od trenutne, trenutni paket treba maknuti (inače ga Windows ponovno odabere).
        var cur = DeviceScanner.Scan().FirstOrDefault(x => x.DeviceId == d.DeviceId) ?? d;
        var exported = new List<(string inf, string dir)>();
        if (!string.IsNullOrEmpty(cur.InfName) && cur.InfName.StartsWith("oem", StringComparison.OrdinalIgnoreCase)
            && ParseVer(opt.Version) < ParseVer(cur.DriverVersion))
        {
            var bdir = Path.Combine(Paths.Backups, "Drivers", DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Path.GetFileNameWithoutExtension(cur.InfName));
            Directory.CreateDirectory(bdir);
            rec.Say($"  Spremam kopiju trenutnog drivera ({cur.InfName})…");
            await Proc.CmdAsync($"pnputil /export-driver {cur.InfName} \"{bdir}\"", 300);
            rec.Say($"  Uklanjam trenutni driver {cur.DriverVersion}…");
            await Proc.CmdAsync($"pnputil /delete-driver {cur.InfName} /uninstall /force", 300, l => rec.Say("    " + l));
            exported.Add((cur.InfName, bdir));

            // Označi u povijesti da prethodna verzija nije radila (korisnik se vratio).
            var hist = DriverHistory.Load();
            var last = hist.Entries.Where(h => d.HardwareIds.Contains(h.HardwareId, StringComparer.OrdinalIgnoreCase) && h.Version == cur.DriverVersion).OrderByDescending(h => h.When).FirstOrDefault();
            if (last != null) { last.Status = "Vraćeno"; hist.Save(); }
        }

        // 3) Instaliraj
        rec.Say($"  Instaliram driver {opt.Version}…");
        var r = await Proc.CmdAsync($"pnputil /add-driver \"{Path.Combine(folder, "*.inf")}\" /subdirs /install", 1800, l => rec.Say("    " + l));
        var published = Regex.Matches(r.Output, @"oem\d+\.inf", RegexOptions.IgnoreCase).Select(m => m.Value.ToLowerInvariant()).Distinct().ToList();
        await Proc.CmdAsync("pnputil /scan-devices", 300);

        // 4) Poništavanje: makni nove pakete, vrati spremljene.
        foreach (var inf in published) rec.UndoCommand($"pnputil /delete-driver {inf} /uninstall /force");
        foreach (var (_, dir) in exported) rec.UndoCommand($"pnputil /add-driver \"{Path.Combine(dir, "*.inf")}\" /subdirs /install");

        // 5) Povijest
        var history = DriverHistory.Load();
        history.Entries.Add(new DriverHistoryEntry
        {
            HardwareId = d.HardwareIds.First(), DeviceName = d.Name, Version = opt.Version, Title = opt.Title ?? opt.Version,
            Folder = folder, When = DateTime.Now, PublishedInfs = published,
            Source = opt.Kind switch { "catalog" => "instalirao cleanWe (Update Catalog)", "local" => "instalirao cleanWe (lokalna mapa)", _ => "instalirao cleanWe (spremljena kopija)" }
        });
        history.Save();

        if (r.ExitCode != 0 && published.Count == 0 && !r.Output.Contains("oem", StringComparison.OrdinalIgnoreCase))
            rec.Say("  ⚠ pnputil nije javio uspješnu instalaciju. Provjerite stanje uređaja nakon ponovnog pokretanja.");
        else
            rec.Say("  Driver je instaliran.");
    }
}

public static class DeviceScanner
{
    public static List<Device> Scan()
    {
        var map = new Dictionary<string, Device>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var s = new ManagementObjectSearcher("SELECT DeviceID, Name, PNPClass, ConfigManagerErrorCode, HardwareID, CompatibleID, Present FROM Win32_PnPEntity");
            foreach (ManagementObject o in s.Get())
            {
                var id = o["DeviceID"] as string;
                if (id == null) continue;
                if (o["Present"] is bool present && !present) continue;
                map[id] = new Device
                {
                    DeviceId = id, Name = o["Name"] as string, Class = o["PNPClass"] as string,
                    ErrorCode = o["ConfigManagerErrorCode"] is uint e ? (int)e : 0,
                    HardwareIds = o["HardwareID"] as string[] ?? Array.Empty<string>(),
                    CompatibleIds = o["CompatibleID"] as string[] ?? Array.Empty<string>()
                };
            }
        }
        catch (Exception ex) { Log.Error("Win32_PnPEntity", ex); }

        try
        {
            using var s = new ManagementObjectSearcher("SELECT DeviceID, DriverVersion, DriverDate, DriverProviderName, InfName FROM Win32_PnPSignedDriver");
            foreach (ManagementObject o in s.Get())
            {
                if (o["DeviceID"] is not string id || !map.TryGetValue(id, out var d)) continue;
                d.DriverVersion = o["DriverVersion"] as string;
                d.DriverProvider = o["DriverProviderName"] as string;
                d.InfName = o["InfName"] as string;
                if (o["DriverDate"] is string dd && dd.Length >= 8)
                {
                    try { d.DriverDate = ManagementDateTimeConverter.ToDateTime(dd); } catch { }
                }
            }
        }
        catch (Exception ex) { Log.Error("Win32_PnPSignedDriver", ex); }

        return map.Values.ToList();
    }
}

/// <summary>Pretraga i preuzimanje s Microsoft Update Cataloga.</summary>
public static class Catalog
{
    private static readonly HttpClient Http = CreateClient();
    /// <summary>Zadnji HTML odgovor pretrage (za automatski test).</summary>
    public static string LastHtml { get; private set; }

    private static HttpClient CreateClient()
    {
        var h = new HttpClient(new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All }) { Timeout = TimeSpan.FromMinutes(30) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) cleanWe");
        return h;
    }

    public static async Task<List<DriverOption>> SearchAsync(Device d)
    {
        var queries = new List<string> { d.ShortId };
        var full = d.HardwareIds.FirstOrDefault();
        if (full != null && full != d.ShortId) queries.Insert(0, full);
        var result = new List<DriverOption>();
        foreach (var q in queries)
        {
            var url = "https://www.catalog.update.microsoft.com/Search.aspx?q=" + Uri.EscapeDataString(q);
            string html;
            try { html = await Http.GetStringAsync(url); LastHtml = html; }
            catch (Exception ex) { Log.Error("Catalog GET", ex); continue; }
            foreach (Match row in Regex.Matches(html, @"<tr id=""([0-9a-fA-F\-]{36})_R\d+""[^>]*>(.*?)</tr>", RegexOptions.Singleline))
            {
                var id = row.Groups[1].Value;
                if (result.Any(r => r.UpdateId == id)) continue;
                var cells = Regex.Matches(row.Groups[2].Value, @"<td[^>]*>(.*?)</td>", RegexOptions.Singleline)
                    .Select(m => WebUtility.HtmlDecode(Regex.Replace(m.Groups[1].Value, "<[^>]+>", " ")).Trim())
                    .Select(t => Regex.Replace(t, @"\s+", " ")).ToList();
                var title = WebUtility.HtmlDecode(Regex.Match(row.Groups[2].Value, @"_link['""][^>]*>\s*(.*?)\s*</a>", RegexOptions.Singleline).Groups[1].Value).Trim();
                var date = cells.Select(c => DateTime.TryParse(c, System.Globalization.CultureInfo.GetCultureInfo("en-US"), System.Globalization.DateTimeStyles.None, out var dt) ? dt : (DateTime?)null).FirstOrDefault(x => x.HasValue);
                // Stupac „Version” za drivere je obično „n/a”; verzija je na kraju naslova („Proizvođač - Klasa - 24.4.26429.0”).
                var ver = cells.FirstOrDefault(c => Regex.IsMatch(c, @"^\d+(\.\d+){1,3}$"))
                          ?? Regex.Matches(title, @"\d+(\.\d+){2,3}").Select(m => m.Value).LastOrDefault();
                var size = cells.Select(c => Regex.Match(c, @"\d+([.,]\d+)?\s?(KB|MB|GB)")).FirstOrDefault(m => m.Success)?.Value;
                result.Add(new DriverOption { Kind = "catalog", UpdateId = id, Title = string.IsNullOrEmpty(title) ? null : title, Version = ver, Date = date, Size = size });
            }
            if (result.Count >= 6) break;
        }
        // Ista verzija se često objavljuje posebno za Windows 10 i 11 — prikazujemo je jednom.
        return result.GroupBy(r => r.Version ?? r.UpdateId).Select(g => g.First())
            .OrderByDescending(r => DriverProvider.ParseVer(r.Version)).ThenByDescending(r => r.Date ?? DateTime.MinValue).Take(10).ToList();
    }

    public static async Task DownloadAsync(string updateId, string folder, Action<string> say)
    {
        say("  Tražim poveznicu za preuzimanje…");
        var body = "updateIDs=" + Uri.EscapeDataString($"[{{\"size\":0,\"languages\":\"\",\"uidInfo\":\"{updateId}\",\"updateID\":\"{updateId}\"}}]");
        var resp = await Http.PostAsync("https://www.catalog.update.microsoft.com/DownloadDialog.aspx",
            new StringContent(body, Encoding.UTF8, "application/x-www-form-urlencoded"));
        var html = await resp.Content.ReadAsStringAsync();
        var urls = Regex.Matches(html, @"\.url\s*=\s*'([^']+)'").Select(m => m.Groups[1].Value).ToList();
        if (urls.Count == 0) throw new Exception("Update Catalog nije vratio poveznicu za preuzimanje.");

        Directory.CreateDirectory(folder);
        var dl = Path.Combine(Path.GetTempPath(), "cleanWe-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dl);
        foreach (var url in urls)
        {
            var file = Path.Combine(dl, Path.GetFileName(new Uri(url).LocalPath));
            say($"  Preuzimam {Path.GetFileName(file)}…");
            using (var s = await Http.GetStreamAsync(url))
            using (var f = File.Create(file))
                await s.CopyToAsync(f);

            if (file.EndsWith(".cab", StringComparison.OrdinalIgnoreCase))
            {
                say("  Raspakiravam…");
                await Proc.RunAsync(Path.Combine(Environment.SystemDirectory, "expand.exe"), $"\"{file}\" -F:* \"{folder}\"", 600);
                // Neki paketi imaju cab unutar caba.
                foreach (var inner in Directory.GetFiles(folder, "*.cab"))
                {
                    var sub = Path.Combine(folder, Path.GetFileNameWithoutExtension(inner));
                    Directory.CreateDirectory(sub);
                    await Proc.RunAsync(Path.Combine(Environment.SystemDirectory, "expand.exe"), $"\"{inner}\" -F:* \"{sub}\"", 600);
                }
            }
            else File.Copy(file, Path.Combine(folder, Path.GetFileName(file)), true);
        }
        try { Directory.Delete(dl, true); } catch { }
        if (Directory.GetFiles(folder, "*.inf", SearchOption.AllDirectories).Length == 0)
            throw new Exception("Preuzeti paket ne sadrži .inf driver.");
    }
}

/// <summary>Traži drivere za uređaj u lokalnoj mapi (npr. D:\Driveri ili USB).</summary>
public static class LocalDrivers
{
    public static List<DriverOption> Find(string root, Device d)
    {
        var ids = d.HardwareIds.Concat(new[] { d.ShortId }).Select(i => i.ToUpperInvariant()).Distinct().ToList();
        var result = new List<DriverOption>();
        IEnumerable<string> infs;
        try { infs = Directory.EnumerateFiles(root, "*.inf", SearchOption.AllDirectories).Take(5000); }
        catch { return result; }
        foreach (var inf in infs)
        {
            string text;
            try
            {
                using var sr = new StreamReader(inf, Encoding.Default, true);
                text = sr.ReadToEnd().ToUpperInvariant();
            }
            catch { continue; }
            if (!ids.Any(text.Contains)) continue;
            var m = Regex.Match(text, @"DRIVERVER\s*=\s*([\d/]+)\s*,\s*([\d.]+)");
            DateTime? date = null;
            if (m.Success && DateTime.TryParseExact(m.Groups[1].Value, "MM/dd/yyyy", null, System.Globalization.DateTimeStyles.None, out var dt)) date = dt;
            result.Add(new DriverOption { Kind = "local", Title = Path.GetFileName(Path.GetDirectoryName(inf)), Version = m.Success ? m.Groups[2].Value : null, Date = date, Folder = Path.GetDirectoryName(inf) });
        }
        return result;
    }
}
