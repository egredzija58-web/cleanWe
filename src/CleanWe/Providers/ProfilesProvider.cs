using CleanWe.Core;

namespace CleanWe.Providers;

/// <summary>Gotovi profili: jednim klikom označe skup promjena iz svih kategorija (pregledate ih i kliknete Primijeni).</summary>
public sealed class ProfilesProvider : ICategoryProvider
{
    public string Id => "profiles";
    public string Name => "Profili";
    public string Group => "Brzi početak";
    public string Icon => "M4 6h16M4 12h10M4 18h6M17 15l2 2 4-4";
    public string Description => "Gotovi skupovi promjena za najčešće potrebe. Profil samo označi promjene u kategorijama lijevo — pregledate ih, po želji maknete kvačice i kliknete Primijeni. Rizične promjene nisu ni u jednom profilu.";

    private sealed record Profile(string Id, string Title, string Sub, string What, string[] Ids);

    private static readonly Profile[] Profiles =
    {
        new("p_basic", "Osnovno i sigurno", "Za svako računalo: manje reklama, smetnji i pozadinskog rada",
            "Promjene koje su korisne gotovo svima i ne mijenjaju način rada: uklanjaju reklame i preporuke, nepotrebne aplikacije, smetnje pri ažuriranju i pozadinski rad Edgea.",
            new[] { "candy", "news", "msextras", "adid", "activity", "tips", "bing", "startrec", "spotlight", "nosyncads", "edgebg", "edgenag", "edgeshortcut",
                    "gamedvr", "bgapps", "deliveryopt", "wurestart", "wudrivers", "nupdate", "nsuggest", "menudelay", "nostartdelay", "stickykeys", "folderspeed",
                    "norecent", "temp", "guard" }),
        new("p_gaming", "Igranje", "Najviše FPS-a i najmanje kašnjenja",
            "Game Mode i GPU raspoređivanje, prednost igri na procesoru (MMCSS i raspoređivač), bez Game DVR-a, bez ubrzanja miša i skočnih Ljepljivih tipki, plan Visoke performanse, manje servisa i aplikacija u pozadini. Xbox aplikacije ostaju (trebaju Game Passu).",
            new[] { "gamemode", "hags", "gamedvr", "mouseaccel", "stickykeys", "prio", "mmcss", "power", "bgapps", "svc", "notransp", "noanim", "nostartdelay",
                    "edgebg", "wudrivers", "wurestart", "deliveryopt", "nupdate", "nsuggest" }),
        new("p_privacy", "Maksimalna privatnost", "Što manje podataka Microsoftu i drugima",
            "Telemetrija Windowsa, Edgea, Officea, NVIDIA-e i razvojnih alata, reklamni ID, povijest aktivnosti, lokacija, Recall i svi AI dodaci, Bing u pretrazi, blokada telemetrije u vatrozidu i bez nedavnih datoteka.",
            new[] { "telemetry", "adid", "activity", "tips", "bing", "location", "recall", "aioff", "copilot", "edgetel", "nvtel", "offtel", "devtel", "fwdiag", "fwapps",
                    "spotlight", "startrec", "norecent", "nosyncads", "edgenag", "deliveryopt", "werr", "nlock" }),
        new("p_lowend", "Slabije računalo", "Manje RAM-a i procesora u upotrebi",
            "Isključuje vizualne efekte, prozirnost i animacije, aplikacije i servise u pozadini, indeksiranje pretrage i izvještaje o greškama, smanjuje pisanje po disku i uklanja aplikacije koje rade u pozadini (vijesti, Teams, igre).",
            new[] { "notransp", "novfx", "noanim", "nosnap", "bgapps", "svc", "searchidx", "werr", "edgebg", "news", "candy", "msextras", "teams", "nostartdelay",
                    "menudelay", "lastaccess", "deliveryopt", "temp", "folderspeed", "gamedvr", "norecent" })
    };

    public Task<List<ItemModel>> LoadAsync()
    {
        var titles = TweakProvider.File.Tweaks.Where(t => WinInfo.Build >= t.MinBuild).ToDictionary(t => t.Id, t => t.Title);
        return Task.FromResult(Profiles.Select(p =>
        {
            var ids = p.Ids.Where(titles.ContainsKey).ToList();
            return new ItemModel
            {
                Id = p.Id, Title = p.Title, Sub = $"{p.Sub} · {ids.Count} promjena", InfoOnly = true, Badge = "Profil", Tone = "info",
                What = p.What + " Tipkom ispod označit ćete sve promjene iz profila.",
                Facts = new() { new[] { "Broj promjena", ids.Count.ToString() }, new[] { "Rizične promjene", "Nisu uključene" } },
                TechLabel = "Uključene promjene", Tech = ids.Select(i => titles[i]).ToList(),
                ActionLabel = $"Označi promjene iz profila ({ids.Count})", Tag = ids
            };
        }).ToList());
    }

    public Task ApplyAsync(ItemModel item, ChoiceModel choice, Recorder rec) => Task.CompletedTask;
}
