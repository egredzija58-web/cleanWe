using CleanWe.Core;
using Microsoft.Win32;

namespace CleanWe.Providers;

/// <summary>
/// Obavijesti: opće postavke (iz tweaks.json, kategorija "notify") i popis aplikacija
/// koje su na ovom računalu registrirale obavijesti, svaka se može isključiti zasebno.
/// </summary>
public sealed class NotificationsProvider : ICategoryProvider
{
    private const string Root = @"HKCU\Software\Microsoft\Windows\CurrentVersion\Notifications\Settings";
    private readonly TweakProvider _tweaks;

    public NotificationsProvider(CategoryDef cat) { _tweaks = new TweakProvider(cat); }

    public string Id => _tweaks.Id;
    public string Name => _tweaks.Name;
    public string Group => _tweaks.Group;
    public string Icon => _tweaks.Icon;
    public string Description => _tweaks.Description;

    private static readonly List<ChoiceModel> Actions = new()
    {
        new() { Id = "off", Label = "Isključi obavijesti", Sub = "Aplikacija više ne prikazuje skočne obavijesti." },
        new() { Id = "on", Label = "Uključi obavijesti", Sub = "Aplikacija ponovno smije prikazivati obavijesti." }
    };

    // Sustavske obavijesti koje već pokrivaju opće stavke iznad.
    private static readonly HashSet<string> Covered = new(StringComparer.OrdinalIgnoreCase)
    {
        "Windows.SystemToast.SecurityAndMaintenance", "Windows.SystemToast.Suggested", "Windows.SystemToast.AutoPlay"
    };

    private static readonly Dictionary<string, string> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Windows.SystemToast.BackgroundAccess"] = "Aplikacije u pozadini",
        ["Windows.SystemToast.BdeUnlock"] = "BitLocker",
        ["Windows.SystemToast.Calling"] = "Pozivi",
        ["Windows.SystemToast.DeviceEnrollmentActivity"] = "Upravljanje uređajem",
        ["Windows.SystemToast.Devices"] = "Uređaji",
        ["Windows.SystemToast.HelloFace"] = "Windows Hello",
        ["Windows.SystemToast.LowDisk"] = "Malo prostora na disku",
        ["Windows.SystemToast.Print.Notification"] = "Ispis",
        ["Windows.SystemToast.StartupApp"] = "Nova aplikacija pri pokretanju",
        ["Windows.SystemToast.WiFiNetworkManager"] = "Wi-Fi mreže",
        ["Windows.SystemToast.Winlogon"] = "Prijava u Windows",
        ["Windows.SystemToast.ServiceInitiatedHealing.Notification"] = "Automatski popravak",
        ["Microsoft.SkyDrive.Desktop"] = "OneDrive",
        ["windows.immersivecontrolpanel_cw5n1h2txyewy!microsoft.windows.immersivecontrolpanel"] = "Postavke",
        ["Microsoft.Windows.SecHealthUI_cw5n1h2txyewy!SecHealthUI"] = "Sigurnost sustava Windows",
        ["MSEdge"] = "Microsoft Edge",
        ["Microsoft.WindowsStore_8wekyb3d8bbwe!App"] = "Microsoft Store"
    };

    public async Task<List<ItemModel>> LoadAsync()
    {
        var items = await _tweaks.LoadAsync();

        // Imena aplikacija iz Start izbornika (AppID → naziv).
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var r = await Proc.PowerShellAsync("Get-StartApps | ForEach-Object { $_.AppID + '|' + $_.Name }", 60);
            foreach (var l in r.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var i = l.LastIndexOf('|');
                if (i > 0) names[l[..i]] = l[(i + 1)..];
            }
        }
        catch { }

        using var key = Reg.Open(Root);
        if (key == null) return items;
        foreach (var app in key.GetSubKeyNames().OrderBy(n => n))
        {
            if (Covered.Contains(app)) continue;
            using var k = key.OpenSubKey(app);
            var enabled = !(k?.GetValue("Enabled") is int e && e == 0);
            var title = Known.TryGetValue(app, out var kn) ? kn : names.TryGetValue(app, out var nm) ? nm : Pretty(app);
            items.Add(new ItemModel
            {
                Id = "ntf:" + app, Title = title, Sub = app, Mono = true,
                Status = enabled ? "Uključene" : "Isključene", StatusTone = enabled ? "neutral" : "ok",
                StatusDetail = enabled ? "Obavijesti ove aplikacije su uključene." : "Obavijesti ove aplikacije su isključene.",
                What = $"Obavijesti aplikacije „{title}”. Odaberite želite li ih isključiti ili ponovno uključiti, označite kvačicu i kliknite Primijeni.",
                Facts = new() { new[] { "Identifikator", app }, new[] { "Može se vratiti", "Da" } },
                Tech = new() { $@"{Root}\{app}", "Enabled = 0 / 1" },
                ChoiceLabel = "Što napraviti", Choices = Actions, DefaultChoice = enabled ? "off" : "on",
                Tag = app
            });
        }
        return items;
    }

    private static string Pretty(string id)
    {
        var s = id.Split('!')[0];
        if (s.Contains('_')) s = s[..s.LastIndexOf('_')];
        s = s.Replace("Windows.SystemToast.", "").Replace("Microsoft.", "");
        return s.Length > 0 ? s : id;
    }

    public Task ScanAsync(List<ItemModel> items) => _tweaks.ScanAsync(items.Where(i => i.Tag is TweakDef).ToList());

    public async Task ApplyAsync(ItemModel item, ChoiceModel choice, Recorder rec)
    {
        if (item.Tag is TweakDef) { await _tweaks.ApplyAsync(item, choice, rec); return; }
        var app = (string)item.Tag;
        var on = (choice?.Id ?? item.DefaultChoice) == "on";
        rec.SetValue($@"{Root}\{app}", "Enabled", RegistryValueKind.DWord, on ? 1 : 0);
        rec.Say($"  Obavijesti „{item.Title}”: {(on ? "uključene" : "isključene")}");
    }
}
