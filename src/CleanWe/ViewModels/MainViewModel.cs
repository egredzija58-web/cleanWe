using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using CleanWe.Core;
using CleanWe.Providers;

namespace CleanWe.ViewModels;

public sealed class NavGroup
{
    public string Name { get; init; }
    public List<CategoryViewModel> Categories { get; init; }
}

public sealed class ConfirmGroup
{
    public string Name { get; init; }
    public List<ConfirmLine> Lines { get; init; }
}

public sealed class ConfirmLine
{
    public string Title { get; init; }
    public bool NoUndo { get; init; }
}

public sealed class MainViewModel : ObservableObject
{
    private static readonly string[] GroupOrder = { "Brzi početak", "Čišćenje", "Privatnost", "Sustav", "Zaštita i vraćanje" };
    private static readonly HashSet<string> Dynamic = new() { "startup", "uninstall", "drivers", "apppower", "check", "notify" };
    /// <summary>Kategorije koje se pri svakom otvaranju učitaju iznova (ako ništa nije označeno), da stanje bude svježe.</summary>
    private static readonly HashSet<string> Rescan = new() { "startup", "uninstall", "apppower", "notify", "check" };

    public ObservableCollection<NavGroup> NavGroups { get; } = new();
    public CategoryViewModel SettingsCategory { get; }
    private readonly CategoryViewModel _sessionsCategory;
    private readonly List<CategoryViewModel> _all = new();

    public ObservableCollection<ItemViewModel> Items { get; } = new();
    public ObservableCollection<SessionViewModel> Sessions { get; } = new();
    public ObservableCollection<string> BusyLog { get; } = new();

    public string EditionText { get; } = WinInfo.EditionName;

    public MainViewModel()
    {
        var providers = new List<ICategoryProvider>();
        providers.Add(new ProfilesProvider());
        providers.AddRange(TweakProvider.File.Categories.Select(c => c.Id == "notify" ? (ICategoryProvider)new NotificationsProvider(c) : new TweakProvider(c)));
        providers.Add(new UninstallProvider());
        providers.Add(new StartupProvider());
        providers.Add(new DriverProvider());
        providers.Add(new ChecksProvider());
        providers.Add(new AppPowerProvider());

        foreach (var p in providers)
            _all.Add(new CategoryViewModel { Provider = p, Id = p.Id, Name = p.Name, Group = p.Group, Icon = p.Icon, Description = p.Description });

        _sessionsCategory = new CategoryViewModel
        {
            Id = "sessions", Name = "Sesije i vraćanje", Group = "Zaštita i vraćanje", IsSessions = true,
            Icon = "M3 12a9 9 0 1 0 3-6.7M3 4v5h5M12 8v4l3 2",
            Description = "Svaki put kad kliknete Primijeni, cleanWe sve promjene zapiše kao jednu sesiju. Ovdje ih možete poništiti. Možete i ručno napraviti točku vraćanja sustava."
        };
        _all.Add(_sessionsCategory);

        SettingsCategory = new CategoryViewModel
        {
            Id = "settings", Name = "Postavke", Group = "", IsSettings = true,
            Icon = "M12 15a3 3 0 1 0 0-6 3 3 0 0 0 0 6zM12 2v3M12 19v3M2 12h3M19 12h3M4.9 4.9l2.1 2.1M17 17l2.1 2.1M4.9 19.1l2.1-2.1M17 7l2.1-2.1",
            Description = "Postavke programa cleanWe. Promjene se primjenjuju odmah, bez tipke Primijeni."
        };

        var order = new[] { "profiles", "debloat", "edge", "uninstall", "startup", "privacy", "network", "perf", "apppower", "look", "explorer", "notify", "drivers", "system", "check", "security", "sessions" };
        foreach (var g in GroupOrder)
            NavGroups.Add(new NavGroup { Name = g, Categories = _all.Where(c => c.Group == g).OrderBy(c => Array.IndexOf(order, c.Id)).ToList() });

        _searchCategory = new CategoryViewModel { Id = "search", Name = "Rezultati pretrage", Group = "", IsSearch = true, Items = new() };
        Select(_all.First(c => c.Id == "profiles"));
    }

    // ───────────── Pretraga kroz sve opcije ─────────────

    private readonly CategoryViewModel _searchCategory;
    private CategoryViewModel _beforeSearch;
    private string _search = "";
    private int _searchGen;
    public string SearchText
    {
        get => _search;
        set { if (Set(ref _search, value ?? "")) _ = RunSearchAsync(); }
    }
    public bool HasSearch => !string.IsNullOrWhiteSpace(_search);
    public RelayCommand ClearSearchCommand => new(() => SearchText = "");

    // ── Pretraga unutar otvorene kategorije (npr. Uninstall po imenu) ──
    private string _filter = "";
    public string FilterText
    {
        get => _filter;
        set { if (Set(ref _filter, value ?? "")) { Raise(nameof(HasFilter)); ApplyFilter(); } }
    }
    public bool HasFilter => !string.IsNullOrEmpty(_filter);
    public RelayCommand ClearFilterCommand => new(() => FilterText = "");

    internal void ApplyFilter()
    {
        if (Current?.Items == null || Current.IsSearch || Current.IsSessions) return;
        var q = Fold(_filter.Trim());
        var words = q.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        Items.Clear();
        foreach (var i in Current.Items)
        {
            if (words.Length > 0)
            {
                var t = Fold($"{i.Title} {i.Sub}");
                if (!words.All(w => t.Contains(w))) continue;
            }
            Items.Add(i);
        }
        Raise(nameof(CatCountText)); Raise(nameof(FilterEmpty));
    }
    public bool FilterEmpty => HasFilter && Items.Count == 0;

    private static string Fold(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var n = s.ToLowerInvariant().Normalize(System.Text.NormalizationForm.FormD);
        var sb = new System.Text.StringBuilder(n.Length);
        foreach (var c in n) if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark) sb.Append(c);
        return sb.ToString().Replace('đ', 'd');
    }

    private async Task RunSearchAsync()
    {
        var gen = ++_searchGen;
        Raise(nameof(HasSearch));
        await Task.Delay(250);
        if (gen != _searchGen) return;
        var q = Fold(_search.Trim());
        if (q.Length == 0)
        {
            if (Current?.IsSearch == true) Select(_beforeSearch ?? _all[0]);
            return;
        }
        if (Current?.IsSearch != true) _beforeSearch = Current;

        // Učitaj kategorije s promjenama (ne one koje skeniraju cijelo računalo)
        foreach (var cat in _all.Where(c => c.Provider is TweakProvider or NotificationsProvider && c.Items == null))
        {
            try { cat.Items = (await cat.Provider.LoadAsync()).Select(m => new ItemViewModel(m, cat)).ToList(); } catch { }
        }
        if (gen != _searchGen) return;
        var words = q.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var hits = _all.Where(c => c.Items != null && !c.IsSessions)
            .SelectMany(c => c.Items.Select(i => (i, text: Fold($"{c.Name} {i.Title} {i.Sub} {i.Model.What} {string.Join(" ", i.Model.Tech)}"), title: Fold(i.Title))))
            .Where(x => words.All(w => x.text.Contains(w)))
            .OrderByDescending(x => words.All(w => x.title.Contains(w)))
            .Select(x => x.i).Take(150).ToList();
        foreach (var old in _searchCategory.Items) old.ShowCategory = false;
        foreach (var h in hits) h.ShowCategory = true;
        _searchCategory.Items = hits;
        Select(_searchCategory);
    }

    // ───────────── Odabir kategorije i stavke ─────────────

    private CategoryViewModel _current;
    public CategoryViewModel Current { get => _current; private set { Set(ref _current, value); RaiseHeader(); } }

    private bool _loading;
    public bool IsLoading { get => _loading; set => Set(ref _loading, value); }

    public RelayCommand SelectCategoryCommand => new(p => Select((CategoryViewModel)p));
    public RelayCommand ToggleItemCommand => new(p => Toggle((ItemViewModel)p));
    public RelayCommand FocusItemCommand => new(p => Focus((ItemViewModel)p));
    public RelayCommand PickChoiceCommand => new(p => PickChoice((ChoiceViewModel)p));
    public RelayCommand PickSessionCommand => new(p => PickSession((SessionViewModel)p));

    public async void Select(CategoryViewModel cat) => await SelectAsync(cat);

    internal IReadOnlyList<CategoryViewModel> AllCategories => _all;

    internal async Task SelectAsync(CategoryViewModel cat)
    {
        foreach (var c in _all.Append(SettingsCategory)) c.IsSelected = c == cat;
        Current = cat;
        IsLoading = false; // indikator vrijedi samo za kategoriju koja je trenutno otvorena
        Items.Clear();
        if (_filter.Length > 0) { _filter = ""; Raise(nameof(FilterText)); Raise(nameof(HasFilter)); Raise(nameof(FilterEmpty)); }
        Sessions.Clear();
        Info = null;

        if (!cat.IsSearch)
        {
            foreach (var old in _searchCategory?.Items ?? new()) old.ShowCategory = false;
            if (!string.IsNullOrEmpty(_search)) { _search = ""; Raise(nameof(SearchText)); Raise(nameof(HasSearch)); }
        }
        if (cat.IsSessions) { await LoadSessionsAsync(); return; }
        if (cat.IsSearch)
        {
            foreach (var i in cat.Items) Items.Add(i);
            RaiseHeader();
            if (Items.Count > 0) Focus(Items[0]);
            else Info = new InfoViewModel { Head = "Pretraga", Title = "Nema rezultata", What = $"Nijedna opcija ne odgovara upitu „{_search}”. Pokušajte s drugom riječi (npr. edge, telemetrija, miš, disk)." };
            return;
        }
        if (cat.IsSettings) { cat.Items ??= BuildSettings(cat); }

        // Svježe stanje: dinamične kategorije se učitaju iznova ako u njima ništa nije označeno.
        if (cat.Loaded && Rescan.Contains(cat.Id) && !cat.Items.Any(i => i.IsChecked)) cat.Items = null;

        if (!cat.Loaded)
        {
            IsLoading = true;
            try
            {
                var models = await cat.Provider.LoadAsync();
                cat.Items = models.Select(m => new ItemViewModel(m, cat)).ToList();
            }
            catch (Exception ex)
            {
                Log.Error("Load " + cat.Id, ex);
                cat.Items = new();
                ShowToast("Greška pri učitavanju: " + ex.Message);
            }
            finally { if (Current == cat) IsLoading = false; }
        }
        if (Current != cat) return;
        foreach (var i in cat.Items) Items.Add(i);
        RaiseHeader();
        if (Items.Count > 0) Focus(Items[0]);
        await ScanAsync(cat);
    }

    private bool _scanning;
    public bool IsScanning { get => _scanning; set => Set(ref _scanning, value); }

    /// <summary>Provjerava što je na računalu već aktivno, neaktivno ili deinstalirano.</summary>
    private async Task ScanAsync(CategoryViewModel cat)
    {
        if (cat.Provider == null || cat.Items == null) return;
        if (cat.Provider is not TweakProvider && cat.Provider is not NotificationsProvider) return; // ostale kategorije stanje čitaju pri učitavanju
        IsScanning = true;
        var tweakItems = cat.Items.Where(i => i.Model.Tag is TweakDef).ToList();
        foreach (var i in tweakItems) { i.Model.SetStatus("Provjeravam…", "neutral", "Provjeravam stanje na računalu…"); i.RefreshStatus(); }
        try { await cat.Provider.ScanAsync(cat.Items.Select(i => i.Model).ToList()); }
        catch (Exception ex) { Log.Error("Scan " + cat.Id, ex); }
        finally { IsScanning = false; }
        foreach (var i in cat.Items) i.RefreshStatus();
        if (_focused != null && cat.Items.Contains(_focused)) BuildInfo(_focused);
        if (Current == cat && tweakItems.Count > 0 && !IsBusy && !IsConfirmOpen && !IsUndoOpen)
        {
            int act = tweakItems.Count(i => i.Model.Status == "Aktivno"), inact = tweakItems.Count(i => i.Model.Status == "Neaktivno"),
                part = tweakItems.Count(i => i.Model.Status == "Djelomično");
            ShowToast($"Provjera gotova: {act} aktivno, {inact} neaktivno" + (part > 0 ? $", {part} djelomično" : "") + ".");
        }
    }

    private void Toggle(ItemViewModel item)
    {
        if (!item.HasBox) { Focus(item); return; }
        if (item.IsPreset)
        {
            var members = item.Category.Items.Where(i => item.Model.Preset.Contains(i.Id)).ToList();
            var on = !members.All(m => m.IsChecked);
            foreach (var m in members) m.IsChecked = on;
            item.IsChecked = on;
        }
        else
        {
            item.IsChecked = !item.IsChecked;
            foreach (var p in item.Category.Items.Where(p => p.IsPreset))
                p.IsChecked = item.Category.Items.Where(i => p.Model.Preset.Contains(i.Id)).All(i => i.IsChecked);
        }
        Focus(item);
        UpdateTotals();
    }

    private ItemViewModel _focused;
    internal async void Focus(ItemViewModel item)
    {
        if (_focused != null) _focused.IsFocused = false;
        _focused = item;
        item.IsFocused = true;
        BuildInfo(item);

        if (item.Model.LazyChoices && !item.ChoicesRequested)
        {
            item.ChoicesRequested = true;
            item.ChoicesLoading = true;
            BuildInfo(item);
            try { item.SetChoices(await item.Category.Provider.LoadChoicesAsync(item.Model)); }
            catch (Exception ex) { Log.Error("LoadChoices", ex); item.SetChoices(new()); }
            finally { item.ChoicesLoading = false; }
            if (_focused == item) BuildInfo(item);
        }
    }

    private void PickChoice(ChoiceViewModel c)
    {
        var item = _focused;
        if (item?.Choices == null || !item.Choices.Contains(c)) return;
        item.Select(c);
        // Kvačicu postavlja samo korisnik; izbor desno samo određuje što će se napraviti.
        if (item.Category.IsSettings) { ApplySetting(item.Id, c.Model.Id); item.Badge = c.Label; }
    }

    private void BuildInfo(ItemViewModel item)
    {
        var m = item.Model;
        Info = new InfoViewModel
        {
            Head = item.Category.IsSettings ? "O ovoj postavci" : "Što ova promjena radi",
            Title = m.Title, Badge = item.Category.IsSettings ? null : m.Badge, Tone = m.Tone, What = m.What,
            Facts = (m.StatusDetail != null ? new[] { new FactViewModel { K = "Stanje", V = m.StatusDetail } } : Array.Empty<FactViewModel>())
                    .Concat(m.Facts.Where(f => f.Length >= 2).Select(f => new FactViewModel { K = f[0], V = f[1] })).ToList(),
            ChoiceLabel = item.ChoicesLoading ? "Tražim verzije drivera…" : item.HasChoices ? m.ChoiceLabel : m.LazyChoices ? "Nije pronađena nijedna verzija" : m.ChoiceLabel,
            Item = item,
            HistoryLabel = m.HistoryLabel,
            History = (m.History ?? new()).Select(h => new HistoryViewModel { Title = h.Title, Detail = h.Detail, Status = h.Status, Tone = h.Tone }).ToList(),
            TechLabel = m.TechLabel ?? "Tehnički detalji",
            Tech = m.Tech.Where(t => !string.IsNullOrEmpty(t)).ToList(),
            Link = m.Link,
            ActionLabel = m.ActionLabel
        };
    }

    private InfoViewModel _info;
    public InfoViewModel Info { get => _info; set => Set(ref _info, value); }

    public RelayCommand OpenLinkCommand => new(() => { if (Info?.Link != null) Proc.OpenUrl(Info.Link); });

    // ───────────── Zaglavlje srednjeg stupca ─────────────

    public string CatName => Current?.Name;
    public string CatDesc => Current?.IsSearch == true ? $"{Current.Items.Count} rezultata za „{_search.Trim()}” iz svih kategorija. Uz svaki rezultat piše kategorija kojoj pripada." : Current?.Description;
    public bool IsNormal => Current != null && !Current.IsSessions && !Current.IsSettings && Current.Id != "profiles";
    public bool IsSessionsView => Current?.IsSessions == true;
    public bool IsDrivers => Current?.Id == "drivers";
    public bool IsAppPower => Current?.Id == "apppower";
    public string CatCountText
    {
        get
        {
            if (Current?.Items == null) return "";
            var real = Current.Items.Where(i => !i.IsPreset && i.HasBox).ToList();
            var shown = HasFilter ? $"prikazano {Items.Count} od {Current.Items.Count} · " : "";
            return $"{shown}{real.Count(i => i.IsChecked)} od {real.Count} odabrano";
        }
    }

    private void RaiseHeader()
    {
        foreach (var n in new[] { nameof(CatName), nameof(CatDesc), nameof(IsNormal), nameof(IsSessionsView), nameof(IsDrivers), nameof(IsAppPower), nameof(CatCountText),
                                  nameof(DriverSourceCatalog), nameof(DriverSourceLocal), nameof(LocalFolderText), nameof(ShowAllDevices), nameof(FooterText), nameof(ApplyLabel), nameof(ApplyEnabled) })
            Raise(n);
    }

    public RelayCommand SelectRecommendedCommand => new(() =>
    {
        if (Current?.Items == null) return;
        foreach (var i in Current.Items.Where(i => i.Model.Rec && i.HasBox && !i.IsPreset)) i.IsChecked = true;
        UpdateTotals();
    });

    public RelayCommand ClearCategoryCommand => new(() =>
    {
        if (Current?.Items == null) return;
        foreach (var i in Current.Items) i.IsChecked = false;
        UpdateTotals();
    });

    public string RecommendedLabel => IsDrivers ? "Odaberi uređaje s problemom ili novijim driverom" : "Odaberi preporučeno";

    // Driveri
    public bool DriverSourceCatalog => AppSettings.Current.DriverSource != "local";
    public bool DriverSourceLocal => AppSettings.Current.DriverSource == "local";
    public string LocalFolderText => string.IsNullOrEmpty(AppSettings.Current.LocalDriverFolder) ? "Mapa nije odabrana" : AppSettings.Current.LocalDriverFolder;
    public bool ShowAllDevices
    {
        get => AppSettings.Current.ShowAllDevices;
        set { AppSettings.Current.ShowAllDevices = value; AppSettings.Save(); Reload(Current); }
    }
    public RelayCommand SourceCatalogCommand => new(() => SetDriverSource("catalog"));
    public RelayCommand SourceLocalCommand => new(() => SetDriverSource("local"));
    public RelayCommand ChooseFolderCommand => new(() =>
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "Odaberite mapu s driverima" };
        if (dlg.ShowDialog() == true)
        {
            AppSettings.Current.LocalDriverFolder = dlg.FolderName;
            AppSettings.Save();
            SetDriverSource("local");
        }
    });
    private void SetDriverSource(string s)
    {
        AppSettings.Current.DriverSource = s;
        AppSettings.Save();
        if (Current?.Items != null) foreach (var i in Current.Items) i.ChoicesRequested = false;
        RaiseHeader();
        if (_focused != null && Current?.Id == "drivers") Focus(_focused);
    }
    public RelayCommand RefreshCommand => new(async () =>
    {
        if (Current?.Provider is TweakProvider) await ScanAsync(Current);
        else Reload(Current);
    });

    public RelayCommand AddProgramCommand => new(() =>
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "Programi (*.exe)|*.exe", Title = "Odaberite program ili igru" };
        if (dlg.ShowDialog() == true)
        {
            AppPowerProvider.AddProgram(dlg.FileName);
            Reload(Current);
        }
    });

    private void Reload(CategoryViewModel cat)
    {
        if (cat == null || cat.IsSettings) return;
        cat.Items = null;
        Select(cat);
    }

    // ───────────── Brojanje i tipka Primijeni ─────────────

    private int _total;
    internal void UpdateTotals()
    {
        _total = 0;
        foreach (var c in _all)
        {
            c.Count = c.Items?.Count(i => i.IsChecked && !i.IsPreset) ?? 0;
            _total += c.Count;
        }
        Raise(nameof(CatCountText)); Raise(nameof(FooterText)); Raise(nameof(ApplyLabel)); Raise(nameof(ApplyEnabled));
    }

    public string FooterText
    {
        get
        {
            if (IsSessionsView)
            {
                var n = Sessions.Count(s => s.WillUndo);
                var ch = Sessions.Where(s => s.WillUndo).Sum(s => s.Session.Changes.Count);
                return n == 0 ? "Odaberite sesiju u srednjem stupcu" : $"Poništit će se sesije 1–{n} ({ch} {Text.Promjena(ch)})";
            }
            var cats = _all.Count(c => c.Count > 0);
            return _total == 0 ? "Ništa nije odabrano" : $"Ukupno odabrano: {_total} u {cats} {(cats == 1 ? "kategoriji" : cats <= 4 ? "kategorije" : "kategorija")}";
        }
    }

    public string ApplyLabel
    {
        get
        {
            if (IsSessionsView)
            {
                var n = Sessions.Count(s => s.WillUndo);
                return n == 0 ? "Poništi" : $"Poništi {n} {Text.Sesija(n)}";
            }
            return _total == 0 ? "Primijeni" : $"Primijeni ({_total})";
        }
    }

    public bool ApplyEnabled => IsSessionsView ? Sessions.Any(s => s.WillUndo) : _total > 0;

    public RelayCommand ApplyCommand => new(() =>
    {
        if (IsSessionsView) OpenUndo(); else OpenConfirm();
    });

    // ───────────── Prozorčić za potvrdu ─────────────

    private bool _confirmOpen;
    public bool IsConfirmOpen { get => _confirmOpen; set => Set(ref _confirmOpen, value); }
    public List<ConfirmGroup> ConfirmGroups { get; private set; } = new();
    public string ConfirmSub { get; private set; }

    private bool _rp = true;
    public bool CreateRestorePoint { get => _rp; set => Set(ref _rp, value); }
    public bool ShowRestorePointOption => AppSettings.Current.AutoRestorePoint == "ask";

    internal void OpenConfirm()
    {
        if (_total == 0) return;
        ConfirmGroups = _all.Where(c => c.Items != null && c.Count > 0).Select(c => new ConfirmGroup
        {
            Name = c.Name,
            Lines = c.Items.Where(i => i.IsChecked && !i.IsPreset).Select(i => new ConfirmLine { Title = i.Title + (i.SelectedChoice != null ? " — " + i.SelectedChoice.Label : "") }).ToList()
        }).ToList();
        ConfirmSub = $"Odabrali ste {_total} {Text.PromjenuAcc(_total)}. Provjerite popis prije primjene.";
        CreateRestorePoint = AppSettings.Current.AutoRestorePoint != "never";
        Raise(nameof(ConfirmGroups)); Raise(nameof(ConfirmSub)); Raise(nameof(ShowRestorePointOption));
        IsConfirmOpen = true;
    }

    public RelayCommand CloseDialogsCommand => new(() => { IsConfirmOpen = false; IsUndoOpen = false; });

    public RelayCommand ConfirmApplyCommand => new(async () =>
    {
        IsConfirmOpen = false;
        await RunApplyAsync();
    });

    // ───────────── Primjena ─────────────

    private bool _busy;
    public bool IsBusy { get => _busy; set => Set(ref _busy, value); }
    private bool _busyDone;
    public bool BusyDone { get => _busyDone; set => Set(ref _busyDone, value); }
    private string _busyTitle;
    public string BusyTitle { get => _busyTitle; set => Set(ref _busyTitle, value); }
    public RelayCommand CloseBusyCommand => new(() => { IsBusy = false; BusyActionLabel = null; });

    private string _busyActionLabel;
    public string BusyActionLabel { get => _busyActionLabel; set => Set(ref _busyActionLabel, value); }
    private Func<Task> _busyAction;
    public RelayCommand BusyActionCommand => new(async () =>
    {
        var a = _busyAction;
        BusyActionLabel = null;
        if (a != null) await a();
    });

    // ───────────── Driveri: ponovno skeniranje i traženje novijih verzija ─────────────

    public RelayCommand RescanDriversCommand => new(async () =>
    {
        var cat = _all.First(c => c.Id == "drivers");
        BusyLog.Clear(); BusyDone = false; BusyTitle = "Skeniram uređaje i tražim nove drivere…"; IsBusy = true;
        Say("Windows ponovno traži uređaje…");
        await Proc.CmdAsync("pnputil /scan-devices", 300);
        cat.Items = null;
        var models = await cat.Provider.LoadAsync();
        cat.Items = models.Select(m => new ItemViewModel(m, cat)).ToList();
        Say($"Pronađeno uređaja: {cat.Items.Count}");
        var newer = 0;
        foreach (var item in cat.Items)
        {
            Say($"▸ {item.Title} ({item.Sub})");
            try
            {
                var choices = await cat.Provider.LoadChoicesAsync(item.Model);
                DriverProvider.UpdateStatus(item.Model, choices);
                item.SetChoices(choices);
                item.ChoicesRequested = true;
                item.RefreshStatus();
                Say("  " + item.Model.StatusDetail);
                if (item.Model.Status == "Novija verzija") newer++;
            }
            catch (Exception ex) { Say("  ⚠ " + ex.Message); }
        }
        Say(newer == 0 ? "Svi uređaji imaju najnovije pronađene drivere." : $"Noviji driver je dostupan za {newer} uređaj(a). Označite ih tipkom „Odaberi uređaje s novijim driverom”.");
        BusyTitle = "Skeniranje je gotovo"; BusyDone = true;
        if (Current == cat) Select(cat);
    });

    private void Say(string line)
    {
        Application.Current.Dispatcher.BeginInvoke(() =>
        {
            BusyLog.Add(line);
            while (BusyLog.Count > 400) BusyLog.RemoveAt(0);
        });
        Log.Write(line);
    }

    internal async Task RunApplyAsync()
    {
        BusyLog.Clear();
        BusyDone = false;
        BusyTitle = "Primjenjujem promjene…";
        IsBusy = true;

        var session = new Session();
        var restart = false;
        var selected = _all.Where(c => c.Items != null && c.Provider != null)
            .SelectMany(c => c.Items.Where(i => i.IsChecked && !i.IsPreset)).ToList();

        await Task.Run(async () =>
        {
            var wantRp = AppSettings.Current.AutoRestorePoint == "always" || (AppSettings.Current.AutoRestorePoint == "ask" && CreateRestorePoint);
            if (wantRp) session.RestorePoint = await RestorePoints.CreateAsync($"cleanWe {DateTime.Now:dd.MM.yyyy HH:mm}", Say);

            foreach (var item in selected)
            {
                var choice = item.SelectedChoice?.Model;
                var change = new SessionChange
                {
                    Category = item.Category.Name, ItemId = item.Id,
                    Title = item.Title + (choice != null ? " → " + choice.Label : "")
                };
                var rec = new Recorder(change, Say);
                Say("▸ " + change.Title);
                try
                {
                    await item.Category.Provider.ApplyAsync(item.Model, choice, rec);
                }
                catch (Exception ex)
                {
                    Log.Error("Apply " + item.Id, ex);
                    Say("  ⚠ Greška: " + ex.Message);
                }
                if (rec.NeedsExplorerRestart) restart = true;
                session.Changes.Add(change);
            }

            if (session.Changes.Count > 0) SessionStore.Save(session);

            if (restart)
            {
                Say("Ponovno pokrećem Explorer…");
                await Proc.CmdAsync("taskkill /f /im explorer.exe", 30);
                Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe")) { UseShellExecute = true });
            }
        });

        Say($"Gotovo. Promjene su zapisane kao nova sesija ({session.Changes.Count} {Text.Promjena(session.Changes.Count)}).");
        BusyTitle = "Gotovo";
        BusyDone = true;

        foreach (var i in selected) i.IsChecked = false;
        foreach (var c in _all.Where(c => c.Items != null))
            foreach (var p in c.Items.Where(p => p.IsPreset)) p.IsChecked = false;
        foreach (var c in _all.Where(c => Dynamic.Contains(c.Id))) c.Items = null;
        UpdateTotals();
        ShowToast($"Gotovo! Primijenjeno: {session.Changes.Count} {Text.Promjena(session.Changes.Count)}. Zapisano kao nova sesija.");
        if (Current != null) Select(Current); // ponovno provjeri stanje odmah nakon primjene
    }

    // ───────────── Sesije ─────────────

    private string _rpLast = "Učitavam…";
    public string RestorePointText { get => _rpLast; set => Set(ref _rpLast, value); }

    private async Task LoadSessionsAsync()
    {
        IsLoading = true;
        var list = await Task.Run(SessionStore.LoadActive);
        IsLoading = false;
        Sessions.Clear();
        for (int i = 0; i < list.Count; i++) Sessions.Add(new SessionViewModel(list[i], i + 1));
        RaiseHeader();
        if (Sessions.Count > 0) FocusSession(Sessions[0]);
        else Info = new InfoViewModel { Head = "Detalji sesije", Title = "Još nema sesija", What = "Kad prvi put primijenite promjene, ovdje će se pojaviti sesija koju možete poništiti." };
        var last = await RestorePoints.LastAsync();
        RestorePointText = last.HasValue ? "Zadnja: " + Text.DateTimeText(last.Value) : "Još nema točke vraćanja";
    }

    private void PickSession(SessionViewModel s)
    {
        var current = Sessions.Count(x => x.WillUndo);
        var n = current == s.Number ? s.Number - 1 : s.Number;
        foreach (var x in Sessions) x.WillUndo = x.Number <= n;
        FocusSession(s);
        RaiseHeader();
    }

    private void FocusSession(SessionViewModel s)
    {
        foreach (var x in Sessions) x.IsFocused = x == s;
        var se = s.Session;
        Info = new InfoViewModel
        {
            Head = "Detalji sesije",
            Title = $"Sesija {s.Number}",
            Badge = s.WillUndo ? "Bit će poništeno" : s.Number == 1 ? "Najnovija" : "Ostaje",
            Tone = s.WillUndo ? "bad" : "info",
            What = $"{Text.DateTimeText(se.When)}. U ovoj sesiji primijenjeno je {se.Changes.Count} {Text.Promjena(se.Changes.Count)}. " +
                   (se.RestorePoint ? "Prije nje napravljena je točka vraćanja sustava." : "Prije nje nije napravljena točka vraćanja."),
            Facts = new()
            {
                new FactViewModel { K = "Promjena", V = se.Changes.Count.ToString() },
                new FactViewModel { K = "Kategorije", V = string.Join(", ", se.Changes.Select(c => c.Category).Distinct()) },
                new FactViewModel { K = "Točka vraćanja", V = se.RestorePoint ? "Da" : "Ne" }
            },
            HistoryLabel = "Promjene u ovoj sesiji",
            History = se.Changes.Select(c => new HistoryViewModel
            {
                Title = c.Title, Detail = c.Category, Status = c.Reversible ? "Vraća se" : "Ne može se vratiti", Tone = c.Reversible ? "ok" : "bad",
                UndoCommand = c.Reversible ? new RelayCommand(async () => await UndoSingleAsync(se, c)) : null
            }).ToList()
        };
    }

    private async Task UndoSingleAsync(Session s, SessionChange c)
    {
        BusyLog.Clear(); BusyDone = false; BusyTitle = "Poništavam jednu promjenu…"; BusyActionLabel = null; IsBusy = true;
        await Task.Run(() => UndoEngine.UndoChangeAsync(s, c, Say));
        if (c.Category is "Izgled" or "File Explorer")
        {
            await Proc.CmdAsync("taskkill /f /im explorer.exe", 30);
            Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe")) { UseShellExecute = true });
        }
        Say("Gotovo. Ostale promjene iz sesije ostaju.");
        BusyTitle = "Promjena je poništena"; BusyDone = true;
        foreach (var cat in _all.Where(x => Dynamic.Contains(x.Id))) cat.Items = null;
        Select(_sessionsCategory);
    }

    public RelayCommand MakeRestorePointCommand => new(async () =>
    {
        BusyLog.Clear(); BusyDone = false; BusyTitle = "Točka vraćanja"; IsBusy = true;
        var ok = await RestorePoints.CreateAsync($"cleanWe (ručno) {DateTime.Now:dd.MM.yyyy HH:mm}", Say);
        BusyTitle = ok ? "Točka vraćanja je napravljena" : "Točka vraćanja nije napravljena";
        BusyDone = true;
        if (ok) RestorePointText = "Zadnja: " + Text.DateTimeText(DateTime.Now);
    });

    private bool _undoOpen;
    public bool IsUndoOpen { get => _undoOpen; set => Set(ref _undoOpen, value); }
    public string UndoTitle { get; private set; }
    public List<ConfirmGroup> UndoGroups { get; private set; } = new();

    private void OpenUndo()
    {
        var list = Sessions.Where(s => s.WillUndo).ToList();
        if (list.Count == 0) return;
        UndoTitle = $"Poništiti {list.Count} {Text.Sesija(list.Count)}?";
        UndoGroups = list.Select(s => new ConfirmGroup
        {
            Name = $"Sesija {s.Number} · {Text.DateTimeText(s.Session.When)}",
            Lines = s.Session.Changes.Select(c => new ConfirmLine { Title = c.Title, NoUndo = !c.Reversible }).ToList()
        }).ToList();
        CreateRestorePoint = AppSettings.Current.AutoRestorePoint != "never";
        Raise(nameof(UndoTitle)); Raise(nameof(UndoGroups));
        IsUndoOpen = true;
    }

    public RelayCommand ConfirmUndoCommand => new(async () =>
    {
        IsUndoOpen = false;
        var list = Sessions.Where(s => s.WillUndo).OrderBy(s => s.Number).ToList(); // 1 = najnovija → prva
        BusyLog.Clear(); BusyDone = false; BusyTitle = "Poništavam sesije…"; IsBusy = true;
        var restart = false;
        await Task.Run(async () =>
        {
            if (CreateRestorePoint) await RestorePoints.CreateAsync($"cleanWe prije poništavanja {DateTime.Now:dd.MM.yyyy HH:mm}", Say);
            foreach (var s in list)
            {
                Say($"▸ Sesija {s.Number} ({Text.DateTimeText(s.Session.When)})");
                await UndoEngine.UndoAsync(s.Session, Say);
                if (s.Session.Changes.Any(c => c.Category == "Izgled")) restart = true;
            }
            if (restart)
            {
                await Proc.CmdAsync("taskkill /f /im explorer.exe", 30);
                Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe")) { UseShellExecute = true });
            }
        });
        var ch = list.Sum(s => s.Session.Changes.Count);
        Say("Gotovo.");
        BusyTitle = "Gotovo"; BusyDone = true;
        foreach (var c in _all.Where(c => Dynamic.Contains(c.Id))) c.Items = null;
        ShowToast($"Poništeno: {list.Count} {Text.Sesija(list.Count).Replace("sesiju", "sesija")} ({ch} {Text.Promjena(ch)}).");
        Select(_sessionsCategory);
    });

    // ───────────── Postavke ─────────────

    private List<ItemViewModel> BuildSettings(CategoryViewModel cat)
    {
        var s = AppSettings.Current;
        ItemModel Mk(string id, string title, string sub, string what, string label, string current, params (string id, string label, string sub)[] opts)
        {
            var m = new ItemModel
            {
                Id = id, Title = title, Sub = sub, What = what, ChoiceLabel = label, DefaultChoice = current, Tone = "info",
                Choices = opts.Select(o => new ChoiceModel { Id = o.id, Label = o.label, Sub = o.sub }).ToList(),
                Facts = new() { new[] { "Primjena", "Odmah" } }
            };
            m.Badge = m.Choices.FirstOrDefault(c => c.Id == current)?.Label;
            return m;
        }
        var list = new List<ItemModel>
        {
            Mk("theme", "Tema", "Svijetla, tamna ili prema postavci Windowsa",
               "Odaberite izgled cleanWea. „Prati Windows” automatski koristi svijetlu ili tamnu temu, ovisno o tome što je postavljeno u Windowsu (Postavke → Personalizacija → Boje).",
               "Tema", s.Theme, ("system", "Prati Windows", "Mijenja se zajedno s temom Windowsa."), ("light", "Svijetla", "Svijetle površine, tamni tekst."), ("dark", "Tamna", "Tamne površine, ugodnije navečer.")),
            Mk("scale", "Veličina sučelja", "Skaliranje teksta i elemenata",
               "Povećava ili smanjuje cijelo sučelje. „Automatski” prati skaliranje zaslona u Windowsu (npr. 125 % na laptopima), pa je tekst oštar i jednake veličine kao u ostalim programima.",
               "Veličina", s.Scale, ("auto", "Automatski (prema Windowsu)", "Prati skaliranje zaslona u Windowsu."), ("100", "100 %", "Standardno."), ("125", "125 %", "Veći tekst i tipke."), ("150", "150 %", "Najveće, za slabiji vid ili velike zaslone.")),
            Mk("accent", "Boja naglaska", "Boja tipki, kvačica i oznaka", "Boja kojom su istaknute tipke, kvačice i odabrane opcije.",
               "Boja", s.Accent, ("#E95420", "Narančasta (Ubuntu)", "Zadano."), ("#3584E4", "Plava", null), ("#2190A4", "Zelenoplava", null), ("#7764D8", "Ljubičasta", null)),
            Mk("autorp", "Točka vraćanja prije primjene", "Automatska zaštita prije svake promjene",
               "Određuje hoće li cleanWe prije svake primjene napraviti točku vraćanja sustava. Windows inače dopušta najviše jednu točku u 24 sata, pa cleanWe to ograničenje privremeno zaobilazi.",
               "Točka vraćanja", s.AutoRestorePoint, ("ask", "Pitaj svaki put", "Kvačica u prozorčiću za potvrdu, uključena po zadanom."), ("always", "Uvijek", "Bez pitanja, prije svake primjene."), ("never", "Nikad", "Nije preporučeno.")),
            Mk("upd", "Ažuriranja cleanWea", "Provjera novih verzija na GitHubu",
               $"cleanWe provjerava postoji li nova verzija na GitHubu ({Updater.Repo}). Ništa se ne instalira bez vašeg pristanka. Trenutna verzija: {Updater.Current.ToString(3)}.",
               "Provjera", s.Updates, ("start", "Pri svakom pokretanju", null), ("week", "Jednom tjedno", null), ("never", "Nikad", null))
        };
        list.Add(new ItemModel
        {
            Id = "export", Title = "Izvezi odabir i primijenjene promjene", Sub = "Spremi u datoteku za drugo računalo", Tone = "info", InfoOnly = true,
            What = "Sprema u .json datoteku sve što je trenutno označeno i sve promjene koje su primijenjene (iz aktivnih sesija). Na drugom računalu datoteku učitate opcijom „Uvezi” i iste promjene se označe.",
            Facts = new() { new[] { "Sadrži", "Samo popis promjena, ne osobne podatke" } }, ActionLabel = "Izvezi u datoteku…"
        });
        list.Add(new ItemModel
        {
            Id = "import", Title = "Uvezi promjene iz datoteke", Sub = "Označi promjene spremljene na drugom računalu", Tone = "info", InfoOnly = true,
            What = "Učitava .json datoteku izvezenu iz cleanWea i označi iste promjene na ovom računalu. Ništa se ne primjenjuje dok ne kliknete Primijeni.",
            Facts = new() { new[] { "Primjena", "Tek nakon tipke Primijeni" } }, ActionLabel = "Uvezi iz datoteke…"
        });
        list.Add(new ItemModel
        {
            Id = "updnow", Title = "Ažuriraj sada", Sub = $"Trenutna verzija {Updater.Current.ToString(3)}", Tone = "info", InfoOnly = true,
            What = $"Odmah provjerava GitHub ({Updater.Repo}). Ako postoji nova verzija, preuzima je, provjerava SHA-256 hash, briše staru verziju, a na njezino mjesto stavlja i pokreće novu. Vaše postavke i sesije ostaju sačuvane.",
            Facts = new()
            {
                new[] { "Trenutna verzija", Updater.Current.ToString(3) },
                new[] { "Zadnja provjera", s.LastUpdateCheck == default ? "Još nije provjereno" : Text.DateTimeText(s.LastUpdateCheck) }
            },
            ActionLabel = "Provjeri i ažuriraj sada"
        });
        return list.Select(m => new ItemViewModel(m, cat)).ToList();
    }

    private sealed class ExportFile
    {
        public string App { get; set; } = "cleanWe";
        public string Version { get; set; }
        public DateTime Created { get; set; }
        public List<ExportItem> Selected { get; set; } = new();
        public List<string> Applied { get; set; } = new();
    }
    private sealed class ExportItem { public string Id { get; set; } public string Choice { get; set; } }

    private void ExportSelection()
    {
        var f = new ExportFile { Version = Updater.Current.ToString(3), Created = DateTime.Now };
        foreach (var c in _all.Where(c => c.Items != null && (c.Provider is TweakProvider or NotificationsProvider)))
            foreach (var i in c.Items.Where(i => i.IsChecked && !i.IsPreset)) f.Selected.Add(new ExportItem { Id = i.Id, Choice = i.SelectedChoice?.Model.Id });
        var tweakIds = TweakProvider.File.Tweaks.Select(t => t.Id).ToHashSet();
        f.Applied = SessionStore.LoadActive().SelectMany(s => s.Changes).Select(ch => ch.ItemId).Where(id => id != null && tweakIds.Contains(id)).Distinct().ToList();
        var dlg = new Microsoft.Win32.SaveFileDialog { Filter = "cleanWe postavke (*.json)|*.json", FileName = $"cleanWe-{Environment.MachineName}-{DateTime.Now:yyyyMMdd}.json" };
        if (dlg.ShowDialog() != true) return;
        Json.Save(dlg.FileName, f);
        ShowToast($"Izvezeno: {f.Selected.Count} označenih i {f.Applied.Count} primijenjenih promjena.");
    }

    private async Task ImportSelectionAsync()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "cleanWe postavke (*.json)|*.json" };
        if (dlg.ShowDialog() != true) return;
        var f = Json.Load<ExportFile>(dlg.FileName);
        var ids = f.Selected.Select(x => x.Id).Concat(f.Applied).Distinct().ToList();
        await MarkTweaksAsync(ids);
        foreach (var x in f.Selected.Where(x => x.Choice != null))
            foreach (var c in _all.Where(c => c.Items != null))
                foreach (var i in c.Items.Where(i => i.Id == x.Id && i.Choices != null))
                {
                    var ch = i.Choices.FirstOrDefault(y => y.Model.Id == x.Choice);
                    if (ch != null) i.Select(ch);
                }
    }

    public RelayCommand InfoActionCommand => new(async () =>
    {
        if (_focused?.Id == "updnow") await UpdateNowAsync();
        else if (_focused?.Id == "export") ExportSelection();
        else if (_focused?.Id == "import") await ImportSelectionAsync();
        else if (_focused?.Category.Id == "profiles" && _focused.Model.Tag is IEnumerable<string> pids) await MarkTweaksAsync(pids);
        else if (_focused?.Id == "perfscore" && _focused.Model.Tag is IEnumerable<string> ids) await MarkTweaksAsync(ids);
    });

    /// <summary>Označi zadane promjene u svim kategorijama (npr. preporuke iz Analize performansi).</summary>
    internal async Task<int> MarkTweaksAsync(IEnumerable<string> ids)
    {
        var set = ids.ToHashSet(StringComparer.OrdinalIgnoreCase);
        int n = 0, cats = 0;
        foreach (var cat in _all.Where(c => c.Provider is TweakProvider or NotificationsProvider))
        {
            if (cat.Items == null)
            {
                try { cat.Items = (await cat.Provider.LoadAsync()).Select(m => new ItemViewModel(m, cat)).ToList(); }
                catch (Exception ex) { Log.Error("Mark load " + cat.Id, ex); continue; }
            }
            var hit = false;
            foreach (var i in cat.Items.Where(i => set.Contains(i.Id) && i.HasBox && !i.IsPreset && !i.IsChecked)) { i.IsChecked = true; n++; hit = true; }
            if (hit) cats++;
        }
        UpdateTotals();
        ShowToast(n == 0 ? "Sve preporučene promjene su već označene."
            : $"Označeno {n} {Text.Promjena(n)} u {cats} {(cats == 1 ? "kategoriji" : cats <= 4 ? "kategorije" : "kategorija")}. Broj uz kategoriju lijevo pokazuje gdje su; pregledajte ih i kliknite Primijeni.");
        return n;
    }

    private async Task UpdateNowAsync()
    {
        BusyLog.Clear(); BusyDone = false; BusyTitle = "Ažuriranje cleanWea"; BusyActionLabel = null; IsBusy = true;
        Say($"Trenutna verzija: {Updater.Current.ToString(3)}");
        Say("Provjeravam GitHub…");
        UpdateInfo info;
        try { info = await Updater.CheckAsync(force: true); }
        catch (Exception ex) { Say("⚠ Provjera nije uspjela: " + ex.Message); BusyTitle = "Ažuriranje nije uspjelo"; BusyDone = true; return; }

        if (info == null) { Say("Na GitHubu još nema objavljene verzije."); BusyTitle = "Nema nove verzije"; BusyDone = true; return; }

        async Task Install()
        {
            BusyDone = false;
            BusyTitle = $"Instaliram cleanWe {info.Version.ToString(3)}…";
            try { await Updater.InstallAsync(info, Say); }
            catch (Exception ex) { Say("⚠ " + ex.Message); BusyTitle = "Ažuriranje nije uspjelo"; BusyDone = true; }
        }

        if (Updater.IsNewer(info))
        {
            Say($"Pronađena je nova verzija: {info.Version.ToString(3)}");
            await Install();
        }
        else
        {
            Say($"Već imate najnoviju verziju ({info.Version.ToString(3)}).");
            BusyTitle = "cleanWe je ažuran";
            BusyActionLabel = "Svejedno ponovno instaliraj";
            _busyAction = Install;
            BusyDone = true;
        }
    }

    internal void ApplySetting(string id, string value)
    {
        var s = AppSettings.Current;
        switch (id)
        {
            case "theme": s.Theme = value; break;
            case "scale": s.Scale = value; break;
            case "accent": s.Accent = value; break;
            case "autorp": s.AutoRestorePoint = value; break;
            case "upd": s.Updates = value; break;
        }
        AppSettings.Save();
        App.ApplyAppearance();
        Raise(nameof(Zoom));
        RefreshTones();
    }

    private double _windowWidth = 1440;
    /// <summary>Širina prozora; povećanje se ograničava da sučelju ostane barem 1100 px (inače stupci postanu preuski).</summary>
    public double WindowWidth { set { _windowWidth = value; Raise(nameof(Zoom)); } }
    public double Zoom
    {
        get
        {
            var want = AppSettings.Current.Scale switch { "125" => 1.25, "150" => 1.5, _ => 1.0 };
            return Math.Max(1.0, Math.Min(want, _windowWidth / 1100.0));
        }
    }

    public void RefreshTones()
    {
        foreach (var c in _all.Append(SettingsCategory).Where(c => c.Items != null))
            foreach (var i in c.Items) i.RefreshTone();
        foreach (var s in Sessions) s.RefreshTone();
        var f = Info; Info = null; Info = f;
    }

    // ───────────── Obavijesti, ažuriranja, čuvar ─────────────

    private string _toast;
    public string Toast { get => _toast; set => Set(ref _toast, value); }
    public RelayCommand CloseToastCommand => new(() => Toast = null);
    private async void ShowToast(string text)
    {
        Toast = text;
        await Task.Delay(8000);
        if (Toast == text) Toast = null;
    }

    private string _banner;
    public string Banner { get => _banner; set => Set(ref _banner, value); }
    private string _bannerAction;
    public string BannerAction { get => _bannerAction; set => Set(ref _bannerAction, value); }
    private Func<Task> _bannerRun;
    public RelayCommand BannerCommand => new(async () => { var r = _bannerRun; Banner = null; if (r != null) await r(); });
    public RelayCommand CloseBannerCommand => new(() => Banner = null);

    /// <summary>Otvara prozor procesa s popisom svega što je Windows vratio.</summary>
    internal void ShowDrift(List<Guard.Drift> drift)
    {
        BusyLog.Clear();
        BusyTitle = "Windows je vratio neke promjene";
        foreach (var g in drift.GroupBy(d => d.Session))
        {
            BusyLog.Add($"Sesija od {Text.DateTimeText(g.Key.When)}:");
            foreach (var d in g) BusyLog.Add("  • " + d.Description);
        }
        BusyLog.Add("");
        BusyLog.Add("Kliknite „Primijeni ponovno” da cleanWe ponovno postavi sve navedeno.");
        BusyDone = true;
        BusyActionLabel = "Primijeni ponovno";
        _busyAction = async () =>
        {
            BusyDone = false;
            BusyTitle = "Ponovno primjenjujem…";
            await Guard.ReapplyAsync(drift, Say);
            Say("Gotovo.");
            BusyTitle = "Promjene su ponovno primijenjene";
            BusyDone = true;
            Banner = null;
        };
        IsBusy = true;
    }

    public async Task StartupChecksAsync(bool guardMode)
    {
        _ = CleanWe.Providers.UninstallProvider.Warmup();
        try
        {
            var drift = await Guard.CheckAsync();
            if (drift.Count > 0)
            {
                Banner = $"Windows je vratio {drift.Count} {(drift.Count == 1 ? "promjenu" : drift.Count <= 4 ? "promjene" : "promjena")} koje je cleanWe napravio (vjerojatno nakon ažuriranja).";
                BannerAction = "Prikaži";
                _bannerRun = () => { ShowDrift(drift); return Task.CompletedTask; };
                ShowDrift(drift);
                return;
            }
            if (guardMode) { Application.Current.Shutdown(); return; }
        }
        catch (Exception ex) { Log.Error("Guard", ex); }

        try
        {
            if (!Updater.ShouldCheckNow()) return;
            var up = await Updater.CheckAsync();
            if (up != null)
            {
                Banner = $"Dostupna je nova verzija cleanWea: {up.Version.ToString(3)} (trenutno {Updater.Current.ToString(3)}).";
                BannerAction = "Ažuriraj";
                _bannerRun = async () =>
                {
                    BusyLog.Clear(); BusyDone = false; BusyTitle = "Ažuriranje"; IsBusy = true;
                    try { await Updater.InstallAsync(up, Say); }
                    catch (Exception ex) { Say("⚠ " + ex.Message); BusyDone = true; }
                };
            }
        }
        catch (Exception ex) { Log.Error("Update check", ex); }
    }
}
