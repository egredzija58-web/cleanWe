using System.Diagnostics;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CleanWe.Core;
using CleanWe.Providers;
using CleanWe.ViewModels;
using Microsoft.Win32;

namespace CleanWe;

/// <summary>
/// Automatski test (cleanWe.exe --selftest &lt;mapa&gt;). Pokreće se na GitHub Actions Windows računalu:
/// otvara svaku kategoriju i snima zaslon, primjenjuje sigurne promjene, provjerava stanje, testira čuvar i poništava sve.
/// </summary>
public static class SelfTest
{
    public static readonly List<string> Errors = new();

    // Sigurne i potpuno povratne promjene za test primjene/poništavanja.
    private static readonly string[] ApplyIds = { "adid", "activity", "bing", "tips", "showext", "taskview", "nlock", "nsound", "gamedvr", "bgapps", "fwdiag", "smartscreen",
                                                  "showhidden", "compact", "folderspeed", "menudelay", "mouseaccel", "deliveryopt", "wudrivers", "prio", "nostartdelay", "edgenag", "mmcss" };

    public static async Task<int> RunAsync(MainWindow w, string outDir)
    {
        Directory.CreateDirectory(outDir);
        var vm = w.ViewModel;
        var sb = new StringBuilder();
        int fails = 0, shot = 0;
        void Line(string s)
        {
            sb.AppendLine(s);
            Log.Write("SELFTEST " + s);
            File.WriteAllText(Path.Combine(outDir, "report.md"), sb.ToString());
        }
        void Fail(string s) { fails++; Line("- ❌ " + s); }
        void Pass(string s) => Line("- ✅ " + s);

        w.WindowState = WindowState.Normal;
        w.Left = 0; w.Top = 0; w.Width = 1440; w.Height = 900;
        await Idle(800);

        Line($"# cleanWe {Updater.Current.ToString(3)} — automatski test");
        Line($"Sustav: {WinInfo.EditionName}, build {WinInfo.Build}, administrator: {WinInfo.IsAdmin}, {DateTime.Now:yyyy-MM-dd HH:mm}");
        Line("");
        Line("## 1. Kategorije (učitavanje i provjera stanja)");

        foreach (var cat in vm.AllCategories.Append(vm.SettingsCategory).ToList())
        {
            var sw = Stopwatch.StartNew();
            try
            {
                await vm.SelectAsync(cat);
                await Idle();
                var count = cat.IsSessions ? vm.Sessions.Count : cat.Items?.Count ?? 0;
                var statuses = cat.Items == null ? "" : string.Join(", ", cat.Items.Where(i => i.Model.Status != null).GroupBy(i => i.Model.Status).Select(g => $"{g.Key}: {g.Count()}"));
                var stuck = cat.Items?.Count(i => i.Model.Status == "Provjeravam…") ?? 0;
                await Shot(w, outDir, $"{++shot:00}-{cat.Id}.png");
                if (stuck > 0) Fail($"{cat.Name}: {stuck} stavki je zapelo na „Provjeravam…”");
                else if (count == 0 && !cat.IsSessions && cat.Id is not ("apppower" or "drivers")) Fail($"{cat.Name}: nema nijedne stavke ({sw.ElapsedMilliseconds} ms)");
                else Pass($"{cat.Name}: {count} stavki · {(statuses.Length > 0 ? statuses : "bez stanja")} · {sw.ElapsedMilliseconds} ms");
            }
            catch (Exception ex) { Fail($"{cat.Name}: {ex.Message}"); Log.Error("SelfTest " + cat.Id, ex); }
        }

        // Driveri: verzije s Update Cataloga za prvi uređaj
        Line("");
        Line("## 2. Driveri (Update Catalog)");
        try
        {
            var drv = vm.AllCategories.First(c => c.Id == "drivers");
            AppSettings.Current.ShowAllDevices = true;
            drv.Items = null;
            await vm.SelectAsync(drv);
            var withPci = drv.Items.Where(i => (i.Sub ?? "").StartsWith("PCI", StringComparison.OrdinalIgnoreCase)).Take(3).ToList();
            Line($"Uređaja: {drv.Items.Count}, testiram pretragu za: {string.Join("; ", withPci.Select(i => i.Sub))}");
            foreach (var item in withPci)
            {
                vm.Focus(item);
                var t = Stopwatch.StartNew();
                while ((item.ChoicesLoading || !item.ChoicesRequested) && t.Elapsed < TimeSpan.FromSeconds(90)) await Task.Delay(300);
                await Idle();
                var n = item.Choices?.Count ?? 0;
                if (n > 0) Pass($"{item.Title} ({item.Sub}): pronađeno {n} verzija, npr. {item.Choices[0].Label} — {item.Choices[0].Sub}");
                else Line($"- ⚠ {item.Title} ({item.Sub}): Update Catalog nije vratio nijednu verziju ({t.ElapsedMilliseconds} ms)");
            }
            await Shot(w, outDir, $"{++shot:00}-drivers-versions.png");
            if (Catalog.LastHtml != null) File.WriteAllText(Path.Combine(outDir, "catalog-search.html"), Catalog.LastHtml);
            // Poznati uređaj (Realtek PCIe GbE) — provjera da pretraga i čitanje verzija rade neovisno o računalu na kojem se test vrti.
            var known = new Device { DeviceId = "TEST", Name = "Realtek PCIe GbE (test)", HardwareIds = new[] { @"PCI\VEN_10EC&DEV_8168" }, DriverVersion = "1.0.0.0" };
            var res = await Catalog.SearchAsync(known);
            var withVer = res.Count(r => !string.IsNullOrEmpty(r.Version));
            if (res.Count == 0) Fail("Update Catalog nije vratio nijedan rezultat za PCI\\VEN_10EC&DEV_8168");
            else if (withVer == 0) Fail($"Update Catalog je vratio {res.Count} rezultata, ali nijednom nije pročitana verzija");
            else Pass($"Realtek PCI\\VEN_10EC&DEV_8168: {res.Count} rezultata, verzije: {string.Join(", ", res.Take(5).Select(r => r.Version + " (" + (r.Date.HasValue ? Text.Date(r.Date.Value) : "?") + ")"))}");
            AppSettings.Current.ShowAllDevices = false;
        }
        catch (Exception ex) { Fail("Driveri: " + ex.Message); }

        // Primjena → provjera → čuvar → poništavanje
        Line("");
        Line("## 3. Primjena i poništavanje");
        var targets = new List<ItemViewModel>();
        var before = new Dictionary<string, string>();
        try
        {
            foreach (var cat in vm.AllCategories.Where(c => c.Provider is TweakProvider or NotificationsProvider))
            {
                if (cat.Items == null) await vm.SelectAsync(cat);
                foreach (var i in cat.Items.Where(i => ApplyIds.Contains(i.Id))) { targets.Add(i); before[i.Id] = i.Model.Status; }
            }
            Line("Prije: " + string.Join(", ", targets.Select(t => $"{t.Id}={before[t.Id]}")));
            foreach (var t in targets) t.IsChecked = true;
            vm.UpdateTotals();

            await vm.SelectAsync(targets[0].Category);
            vm.OpenConfirm();
            await Idle();
            await Shot(w, outDir, $"{++shot:00}-confirm-dialog.png");
            vm.IsConfirmOpen = false;

            vm.CreateRestorePoint = false;
            await vm.RunApplyAsync();
            await Idle(1000);
            await Shot(w, outDir, $"{++shot:00}-apply-log.png");
            vm.CloseBusyCommand.Execute(null);

            var sessions = SessionStore.LoadActive();
            if (sessions.Count == 0) Fail("Nakon primjene nije zapisana nijedna sesija");
            else Pass($"Sesija zapisana: {sessions[0].Changes.Count} promjena, {sessions[0].Changes.Sum(c => c.Undo.Count)} koraka za poništavanje");

            await RescanAsync(vm, targets);
            foreach (var t in targets)
            {
                var def = (TweakDef)t.Model.Tag;
                var want = def.Polarity == "on" ? "Aktivno" : "Neaktivno";
                if (t.Model.Status == want) Pass($"{t.Title}: nakon primjene „{t.Model.Status}”");
                else Fail($"{t.Title}: nakon primjene „{t.Model.Status}”, očekivano „{want}”");
            }
            await vm.SelectAsync(targets[0].Category);
            await Idle();
            await Shot(w, outDir, $"{++shot:00}-after-apply.png");

            // Čuvar: glumimo da je Windows vratio postavku
            using (var k = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\AdvertisingInfo", true))
                k.SetValue("Enabled", 1, RegistryValueKind.DWord);
            var drift = await Guard.CheckAsync();
            if (drift.Any(d => d.Value.Name == "Enabled" && d.Value.Path.Contains("AdvertisingInfo"))) Pass($"Čuvar je otkrio vraćenu postavku ({drift.Count} ukupno)");
            else Fail("Čuvar nije otkrio ručno vraćenu postavku AdvertisingInfo\\Enabled");
            vm.ShowDrift(drift);
            await Idle();
            await Shot(w, outDir, $"{++shot:00}-guard-dialog.png");
            await Guard.ReapplyAsync(drift, _ => { });
            vm.CloseBusyCommand.Execute(null);
            if ((await Guard.CheckAsync()).Count == 0) Pass("Čuvar je ponovno primijenio postavku");
            else Fail("Nakon „Primijeni ponovno” čuvar i dalje vidi razlike");

            // Poništavanje jedne promjene (ostale ostaju)
            var one = SessionStore.LoadActive().First();
            var single = one.Changes.First(c => c.ItemId == "showhidden");
            await UndoEngine.UndoChangeAsync(one, single, _ => { });
            await RescanAsync(vm, targets);
            var sh = targets.First(t => t.Id == "showhidden");
            var other = targets.First(t => t.Id == "menudelay");
            if (sh.Model.Status == before["showhidden"] && other.Model.Status == "Aktivno") Pass("Poništavanje jedne promjene: „Prikaži skrivene datoteke” vraćeno, ostale promjene su ostale");
            else Fail($"Poništavanje jedne promjene: showhidden={sh.Model.Status} (prije {before["showhidden"]}), menudelay={other.Model.Status}");

            // Poništavanje ostatka sesije
            var sess = SessionStore.LoadActive().First();
            await UndoEngine.UndoAsync(sess, _ => { });
            await RescanAsync(vm, targets);
            foreach (var t in targets)
            {
                if (t.Model.Status == before[t.Id]) Pass($"{t.Title}: nakon poništavanja opet „{t.Model.Status}”");
                else Fail($"{t.Title}: nakon poništavanja „{t.Model.Status}”, prije je bilo „{before[t.Id]}”");
            }
            if (SessionStore.LoadActive().Any(s => s.Id == sess.Id)) Fail("Poništena sesija se i dalje prikazuje kao aktivna");
            else Pass("Poništena sesija je uklonjena s popisa");
        }
        catch (Exception ex) { Fail("Primjena/poništavanje: " + ex); }

        // Teme i veličina
        Line("");
        Line("## 4. Tema i veličina sučelja");
        try
        {
            await vm.SelectAsync(vm.AllCategories.First(c => c.Id == "privacy"));
            vm.ApplySetting("theme", "dark"); await Idle();
            await Shot(w, outDir, $"{++shot:00}-dark-theme.png");
            vm.ApplySetting("scale", "125"); await Idle();
            await Shot(w, outDir, $"{++shot:00}-dark-125.png");
            vm.ApplySetting("scale", "auto"); vm.ApplySetting("theme", "light"); await Idle();
            Pass("Tamna tema i veličina 125 % (vidi snimke)");
        }
        catch (Exception ex) { Fail("Tema: " + ex.Message); }


        // Analiza performansi
        Line("");
        Line("## 4b. Analiza performansi");
        try
        {
            var chk = vm.AllCategories.First(c => c.Id == "check");
            await vm.SelectAsync(chk);
            var perf = chk.Items?.FirstOrDefault(i => i.Id == "perfscore");
            if (perf == null) Fail("Analiza performansi nije na popisu");
            else
            {
                Pass($"Analiza performansi: {perf.Model.Status}, {perf.Model.History?.Count ?? 0} preporuka: " + string.Join("; ", (perf.Model.History ?? new()).Select(h => $"{h.Title} ({h.Status})")));
                vm.Focus(perf); await Idle();
                await Shot(w, outDir, $"{++shot:00}-perf-analysis.png");
                if (perf.Model.Tag is IEnumerable<string> ids && ids.Any())
                {
                    var marked = await vm.MarkTweaksAsync(ids);
                    if (marked > 0) Pass($"„Označi preporučene promjene” označila je {marked} promjena"); else Fail("Označavanje preporuka nije označilo ništa");
                    foreach (var c in vm.AllCategories.Where(c => c.Items != null)) foreach (var i in c.Items) i.IsChecked = false;
                    vm.UpdateTotals();
                }
            }
        }
        catch (Exception ex) { Fail("Analiza performansi: " + ex.Message); }

        // Pretraga i profili
        Line("");
        Line("## 4c. Pretraga i profili");
        try
        {
            vm.SearchText = "telemetrija";
            var t0 = Stopwatch.StartNew();
            while (vm.Current?.IsSearch != true && t0.Elapsed < TimeSpan.FromSeconds(20)) await Task.Delay(200);
            await Idle();
            var n = vm.Items.Count;
            await Shot(w, outDir, $"{++shot:00}-search.png");
            if (n >= 3) Pass($"Pretraga „telemetrija”: {n} rezultata ({string.Join(", ", vm.Items.Take(5).Select(i => i.Title))}…)"); else Fail($"Pretraga „telemetrija” vratila je samo {n} rezultata");
            vm.SearchText = "";
            await Task.Delay(600);

            var prof = vm.AllCategories.First(c => c.Id == "profiles");
            await vm.SelectAsync(prof);
            var basic = prof.Items.First(i => i.Id == "p_basic");
            vm.Focus(basic); await Idle();
            await Shot(w, outDir, $"{++shot:00}-profiles.png");
            var marked = await vm.MarkTweaksAsync((IEnumerable<string>)basic.Model.Tag);
            if (marked >= 15) Pass($"Profil „Osnovno i sigurno” označio je {marked} promjena"); else Fail($"Profil je označio samo {marked} promjena");
            foreach (var c in vm.AllCategories.Where(c => c.Items != null)) foreach (var i in c.Items) i.IsChecked = false;
            vm.UpdateTotals();
        }
        catch (Exception ex) { Fail("Pretraga/profili: " + ex.Message); }

        // Pokretanje i deinstalacija (testni unosi)
        Line("");
        Line("## 5. Pokretanje i deinstalacija");
        try
        {
            const string runKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
            using (var k = Registry.CurrentUser.CreateSubKey(runKey, true)) k.SetValue("cleanWeTest", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "notepad.exe"));
            var sp = new StartupProvider();
            var list = await sp.LoadAsync();
            var kinds = string.Join(", ", list.Select(i => ((StartupProvider.Entry)i.Tag).Kind).GroupBy(x => x).Select(g => $"{g.Key}: {g.Count()}"));
            var it = list.FirstOrDefault(i => i.Title.StartsWith("cleanWeTest"));
            if (it == null) Fail($"Testni unos u Run nije pronađen (ukupno {list.Count} stavki: {kinds})");
            else
            {
                Pass($"Pokretanje: {list.Count} stavki ({kinds}), testni unos pronađen kao „{it.Status}”");
                var change = new SessionChange { Title = "test" };
                await sp.ApplyAsync(it, it.Choices.First(c => c.Id == "disable"), new Recorder(change, _ => { }));
                var after = (await sp.LoadAsync()).FirstOrDefault(i => i.Title.StartsWith("cleanWeTest"));
                if (after?.Status == "Neaktivno") Pass("Isključivanje iz pokretanja: stanje „Neaktivno”"); else Fail($"Nakon isključivanja stanje je „{after?.Status}”");
                await UndoEngine.UndoAsync(new Session { Changes = { change } }, _ => { });
                after = (await sp.LoadAsync()).FirstOrDefault(i => i.Title.StartsWith("cleanWeTest"));
                if (after?.Status == "Aktivno") Pass("Poništavanje: ponovno „Aktivno”"); else Fail($"Nakon poništavanja stanje je „{after?.Status}”");
            }
            using (var k = Registry.CurrentUser.OpenSubKey(runKey, true)) k?.DeleteValue("cleanWeTest", false);

            // Deinstalacija: program koji se stvarno ukloni (+ čišćenje ostataka) i program čiji deinstalacijski program ne napravi ništa
            const string un = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\";
            var dir = Path.Combine(Path.GetPathRoot(Environment.SystemDirectory)!, "cleanWeTest", "App");
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "app.txt"), "test");
            // Ostaci koje dubinsko čišćenje mora naći, i kontrolni ključ/mapa koje ne smije dirati
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            var localData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            Directory.CreateDirectory(Path.Combine(appData, "cleanWeTestCo", "cleanWe Test App"));
            File.WriteAllText(Path.Combine(appData, "cleanWeTestCo", "cleanWe Test App", "settings.ini"), "x=1");
            Directory.CreateDirectory(Path.Combine(localData, "cleanWe Test App", "cache"));
            Directory.CreateDirectory(Path.Combine(localData, "cleanWeKeepMe"));
            using (var k = Registry.CurrentUser.CreateSubKey(@"Software\cleanWeTestCo\cleanWe Test App", true)) k.SetValue("Lang", "hr");
            using (var k = Registry.CurrentUser.CreateSubKey(@"Software\cleanWeKeepMe", true)) k.SetValue("x", 1);
            using (var k = Registry.CurrentUser.CreateSubKey(un + "cleanWeTestComp", true))
            {
                k.SetValue("DisplayName", "cleanWe Test Component");
                k.SetValue("UninstallString", "cmd.exe /c exit 0");
                k.SetValue("SystemComponent", 1, RegistryValueKind.DWord);
            }
            using (var k = Registry.CurrentUser.CreateSubKey(un + "cleanWeTestOk", true))
            {
                k.SetValue("DisplayName", "cleanWe Test App");
                k.SetValue("Publisher", "cleanWeTestCo Ltd.");
                k.SetValue("InstallLocation", dir);
                k.SetValue("UninstallString", $@"cmd.exe /c reg delete ""HKCU\{un}cleanWeTestOk"" /f");
            }
            using (var k = Registry.CurrentUser.CreateSubKey(un + "cleanWeTestBad", true))
            {
                k.SetValue("DisplayName", "cleanWe Test Stuck");
                k.SetValue("UninstallString", "cmd.exe /c exit 0");
            }
            using (var k = Registry.CurrentUser.CreateSubKey(un + "cleanWeTestNoUn", true))
            {
                k.SetValue("DisplayName", "cleanWe Test NoUninstaller");
            }
            var portDir = Path.Combine(Path.GetPathRoot(Environment.SystemDirectory)!, "cleanWePortableTest");
            Directory.CreateDirectory(portDir);
            File.Copy(Path.Combine(Environment.SystemDirectory, "where.exe"), Path.Combine(portDir, "porttool.exe"), true);
            var up = new UninstallProvider();
            var apps = await up.LoadAsync();
            Line($"- Izvori: {UninstallProvider.LastStats}");
            foreach (var g in apps.GroupBy(a => ((UninstallProvider.Entry)a.Tag).Kind)) Line($"  - {g.Key}: {g.Count()} (npr. {string.Join("; ", g.Take(3).Select(a => a.Title))})");
            if (apps.Any(a => a.Title == "cleanWe Test NoUninstaller")) Pass("Program bez deinstalacijskog programa je na popisu");
            else Fail("Program bez UninstallString nije na popisu");
            var pt = apps.FirstOrDefault(a => a.Title.StartsWith("cleanWePortableTest"));
            if (pt != null) Pass("Neregistrirani (portable) program pronađen: " + pt.Title);
            else Fail("Neregistrirani program u C:\\cleanWePortableTest nije pronađen");
            try
            {
                var cpList = await UninstallProvider.ScanControlPanelAsync();
                var have = apps.Select(a => UninstallProvider.NormName(a.Title)).ToHashSet();
                var miss = cpList.Where(c => !have.Contains(UninstallProvider.NormName(c.Name))).Select(c => c.Name).ToList();
                if (cpList.Count == 0) Line("- Upravljačka ploča nije vratila popis (poslužitelj bez ljuske?)");
                else if (miss.Count == 0) Pass($"Svih {cpList.Count} programa iz Upravljačke ploče je u cleanWeu");
                else Fail($"Nedostaje {miss.Count} od {cpList.Count} programa iz Upravljačke ploče: {string.Join(", ", miss.Take(10))}");
            }
            catch (Exception ex) { Fail("Usporedba s Upravljačkom pločom: " + ex.Message); }
            if (pt != null)
            {
                await up.ApplyAsync(pt, pt.Choices[0], new Recorder(new SessionChange(), l => Log.Write("UNTEST " + l)));
                if (!Directory.Exists(portDir)) Pass("Neregistrirani program je obrisan (mapa u Košu za smeće)"); else Fail("Mapa neregistriranog programa nije obrisana");
            }
            var nou = apps.FirstOrDefault(a => a.Title == "cleanWe Test NoUninstaller");
            if (nou != null)
            {
                await up.ApplyAsync(nou, nou.Choices[0], new Recorder(new SessionChange(), _ => { }));
                if (Registry.CurrentUser.OpenSubKey(un + "cleanWeTestNoUn") == null) Pass("Program bez deinstalacijskog programa uklonjen ručno"); else Fail("Unos bez deinstalacijskog programa nije uklonjen");
            }
            try { Directory.Delete(portDir, true); } catch { }
            var store = apps.Count(a => ((UninstallProvider.Entry)a.Tag).Store);
            var ok = apps.FirstOrDefault(a => a.Title == "cleanWe Test App");
            var bad = apps.FirstOrDefault(a => a.Title == "cleanWe Test Stuck");
            if (ok == null || bad == null) Fail($"Testni programi nisu na popisu (ukupno {apps.Count})");
            else
            {
                Pass($"Uninstall: {apps.Count} programa (od toga {store} iz Microsoft Storea), testni programi pronađeni");
                await up.ApplyAsync(ok, ok.Choices.First(c => c.Id == "clean"), new Recorder(new SessionChange(), l => Log.Write("UNTEST " + l)));
                var keyGone = Registry.CurrentUser.OpenSubKey(un + "cleanWeTestOk") == null;
                if (keyGone && !Directory.Exists(dir)) Pass("Deinstaliraj i očisti ostatke: unos i mapa programa su uklonjeni");
                else Fail($"Nakon deinstalacije: unos postoji={!keyGone}, mapa postoji={Directory.Exists(dir)}");
                var left = new List<string>();
                if (Directory.Exists(Path.Combine(appData, "cleanWeTestCo"))) left.Add("AppData\\cleanWeTestCo");
                if (Directory.Exists(Path.Combine(localData, "cleanWe Test App"))) left.Add("LocalAppData\\cleanWe Test App");
                if (Registry.CurrentUser.OpenSubKey(@"Software\cleanWeTestCo") != null) left.Add("HKCU\\Software\\cleanWeTestCo");
                if (left.Count == 0) Pass("Dubinsko čišćenje: obrisani podaci u AppData, LocalAppData i ključ izdavača u registru");
                else Fail("Dubinsko čišćenje nije obrisalo: " + string.Join(", ", left));
                var keep = Directory.Exists(Path.Combine(localData, "cleanWeKeepMe")) && Registry.CurrentUser.OpenSubKey(@"Software\cleanWeKeepMe") != null;
                if (keep) Pass("Dubinsko čišćenje nije diralo tuđe mape i ključeve"); else Fail("Dubinsko čišćenje obrisalo je nešto što nije pripadalo programu!");
                var regBackups = Directory.Exists(Path.Combine(Paths.Backups, "Registry")) ? Directory.GetFiles(Path.Combine(Paths.Backups, "Registry"), "*.reg", SearchOption.AllDirectories).Length : 0;
                if (regBackups > 0) Pass($"Ključevi registra spremljeni prije brisanja ({regBackups} .reg datoteka)"); else Fail("Nema sigurnosne kopije obrisanih ključeva registra");
                if (apps.Any(a => a.Title == "cleanWe Test Component" && a.Badge == "Komponenta")) Pass("Sustavske komponente su vidljive na popisu (oznaka „Komponenta”)");
                else Fail("Sustavska komponenta nije na popisu");

                try
                {
                    await up.ApplyAsync(bad, bad.Choices.First(c => c.Id == "normal"), new Recorder(new SessionChange(), _ => { }));
                    Fail("Deinstalacija koja ništa ne napravi prijavljena je kao uspješna");
                }
                catch (Exception ex) when (ex.Message.Contains("i dalje instaliran")) { Pass("Neuspjela deinstalacija je ispravno prijavljena: „" + ex.Message[..Math.Min(80, ex.Message.Length)] + "…”"); }
                await up.ApplyAsync(bad, bad.Choices.First(c => c.Id == "clean"), new Recorder(new SessionChange(), _ => { }));
                if (Registry.CurrentUser.OpenSubKey(un + "cleanWeTestBad") == null) Pass("Čišćenje ostataka uklonilo je i zaglavljeni unos");
                else Fail("Zaglavljeni unos nije uklonjen čišćenjem ostataka");
            }
            Registry.CurrentUser.DeleteSubKeyTree(un + "cleanWeTestOk", false);
            Registry.CurrentUser.DeleteSubKeyTree(un + "cleanWeTestBad", false);
            Registry.CurrentUser.DeleteSubKeyTree(un + "cleanWeTestComp", false);
            Registry.CurrentUser.DeleteSubKeyTree(@"Software\cleanWeKeepMe", false);
            try { Directory.Delete(Path.Combine(localData, "cleanWeKeepMe"), true); } catch { }
            try { Directory.Delete(Path.GetDirectoryName(dir)!, true); } catch { }

            await vm.SelectAsync(vm.AllCategories.First(c => c.Id == "startup"));
            await Idle();
            await Shot(w, outDir, $"{++shot:00}-startup.png");
            await vm.SelectAsync(vm.AllCategories.First(c => c.Id == "uninstall"));
            await Idle();
            await Shot(w, outDir, $"{++shot:00}-uninstall.png");
            var total = vm.Items.Count;
            vm.FilterText = "microsoft";
            await Idle();
            var filtered = vm.Items.Count;
            await Shot(w, outDir, $"{++shot:00}-uninstall-search.png");
            if (filtered > 0 && filtered < total && vm.Items.All(i => (i.Title + " " + i.Sub).Contains("icrosoft", StringComparison.OrdinalIgnoreCase)))
                Pass($"Pretraga u Uninstallu: „microsoft” → {filtered} od {total}");
            else Fail($"Pretraga u Uninstallu ne radi ({filtered} od {total})");
            vm.FilterText = "";
        }
        catch (Exception ex) { Fail("Pokretanje/deinstalacija: " + ex); }

        Line("");
        Line("## 6. Greške sučelja");
        if (Errors.Count == 0) Pass("Nijedna neobrađena greška u sučelju");
        foreach (var e in Errors) Fail("Neobrađena greška: " + e);

        Line("");
        Line(fails == 0 ? "**Rezultat: sve prošlo.**" : $"**Rezultat: {fails} grešaka.**");
        return fails;
    }

    private static async Task RescanAsync(MainViewModel vm, List<ItemViewModel> targets)
    {
        foreach (var g in targets.GroupBy(t => t.Category))
        {
            var models = g.Key.Items?.Select(i => i.Model).ToList() ?? g.Select(t => t.Model).ToList();
            foreach (var t in g.Where(t => !models.Contains(t.Model))) models.Add(t.Model);
            await g.Key.Provider.ScanAsync(models);
            foreach (var t in g) t.RefreshStatus();
        }
    }

    private static async Task Idle(int extraMs = 400)
    {
        await Application.Current.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        await Task.Delay(extraMs);
        await Application.Current.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
    }

    private static Task Shot(Window w, string dir, string name)
    {
        var el = (FrameworkElement)w.Content;
        el.UpdateLayout();
        var width = (int)Math.Max(1, el.ActualWidth);
        var height = (int)Math.Max(1, el.ActualHeight);
        var rtb = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(el);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var f = File.Create(Path.Combine(dir, name));
        enc.Save(f);
        return Task.CompletedTask;
    }
}
