namespace CleanWe.Core;

/// <summary>Jedna opcija u srednjem stupcu (tweak, uređaj, program, sesija…).</summary>
public sealed class ItemModel
{
    public string Id { get; set; }
    public string Title { get; set; }
    public string Sub { get; set; }
    public bool Mono { get; set; }
    public string Badge { get; set; }
    public string Tone { get; set; } = "info";
    public bool Rec { get; set; }
    public string What { get; set; }
    public List<string[]> Facts { get; set; } = new();
    public List<string> Tech { get; set; } = new();
    public string TechLabel { get; set; }
    /// <summary>Paket: kvačica označi sve navedene stavke iste kategorije.</summary>
    public List<string> Preset { get; set; }
    public string ChoiceLabel { get; set; }
    public List<ChoiceModel> Choices { get; set; }
    public string DefaultChoice { get; set; }
    /// <summary>Izbori se učitavaju tek kad korisnik klikne stavku (npr. verzije drivera).</summary>
    public bool LazyChoices { get; set; }
    public string HistoryLabel { get; set; }
    public List<HistoryModel> History { get; set; }
    /// <summary>Samo informacija, bez kvačice.</summary>
    public bool InfoOnly { get; set; }
    public string Link { get; set; }
    /// <summary>Tipka u desnom stupcu koja odmah izvršava radnju (npr. „Ažuriraj sada”).</summary>
    public string ActionLabel { get; set; }
    public object Tag { get; set; }

    /// <summary>Stanje na računalu: Aktivno, Neaktivno, Deinstalirano, Instalirano… (prikazuje se lijevo od oznake).</summary>
    public string Status { get; set; }
    public string StatusTone { get; set; } = "neutral";
    public string StatusDetail { get; set; }

    public void SetStatus(string status, string tone, string detail)
    {
        Status = status; StatusTone = tone; StatusDetail = detail;
    }
}

public sealed class ChoiceModel
{
    public string Id { get; set; }
    public string Label { get; set; }
    public string Sub { get; set; }
    public string Badge { get; set; }
    public string Tone { get; set; } = "info";
    public object Tag { get; set; }
}

public sealed class HistoryModel
{
    public string Title { get; set; }
    public string Detail { get; set; }
    public string Status { get; set; }
    public string Tone { get; set; } = "info";
}

/// <summary>Izvor stavki za jednu glavnu opciju u lijevom stupcu.</summary>
public interface ICategoryProvider
{
    string Id { get; }
    string Name { get; }
    string Group { get; }
    string Icon { get; }
    string Description { get; }
    Task<List<ItemModel>> LoadAsync();
    Task<List<ChoiceModel>> LoadChoicesAsync(ItemModel item) => Task.FromResult(item.Choices);
    /// <summary>Provjerava stanje stavki na računalu (poziva se pri svakom otvaranju kategorije).</summary>
    Task ScanAsync(List<ItemModel> items) => Task.CompletedTask;
    Task ApplyAsync(ItemModel item, ChoiceModel choice, Recorder rec);
}
