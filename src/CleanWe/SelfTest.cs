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
    private static readonly string[] ApplyIds = { "adid", "activity", "bing", "tips", "showext", "taskview", "nlock", "nsound", "gamedvr", "bgapps", "fwdiag", "smartscreen" };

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

            // Poništavanje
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

        Line("");
        Line("## 5. Greške sučelja");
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
