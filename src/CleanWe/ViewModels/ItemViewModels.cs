using System.Collections.ObjectModel;
using CleanWe.Core;

namespace CleanWe.ViewModels;

public sealed class CategoryViewModel : ObservableObject
{
    public ICategoryProvider Provider { get; init; }
    public string Id { get; init; }
    public string Name { get; init; }
    public string Group { get; init; }
    public string Icon { get; init; }
    public string Description { get; init; }
    public bool IsSessions { get; init; }
    public bool IsSettings { get; init; }
    public bool IsSearch { get; init; }

    public List<ItemViewModel> Items { get; set; }
    public bool Loaded => Items != null;

    private bool _selected;
    public bool IsSelected { get => _selected; set => Set(ref _selected, value); }

    private int _count;
    public int Count { get => _count; set { if (Set(ref _count, value)) Raise(nameof(HasCount)); } }
    public bool HasCount => Count > 0;
}

public sealed class ChoiceViewModel : ObservableObject
{
    public ChoiceModel Model { get; }
    public ChoiceViewModel(ChoiceModel m) { Model = m; }
    public string Label => Model.Label;
    public string Sub => Model.Sub;
    public string Badge => Model.Badge;
    public string Tone => Model.Tone;
    public bool HasSub => !string.IsNullOrWhiteSpace(Model.Sub);
    private bool _sel;
    public bool IsSelected { get => _sel; set => Set(ref _sel, value); }
    public void RefreshTone() => Raise(nameof(Tone));
}

public sealed class FactViewModel
{
    public string K { get; init; }
    public string V { get; init; }
}

public sealed class ItemViewModel : ObservableObject
{
    public ItemModel Model { get; }
    public CategoryViewModel Category { get; }
    public ItemViewModel(ItemModel m, CategoryViewModel cat)
    {
        Model = m;
        Category = cat;
        if (m.Choices != null) SetChoices(m.Choices);
    }

    public string Id => Model.Id;
    public string Title => Model.Title;
    public string Sub => Model.Sub;
    public bool Mono => Model.Mono;
    public string Badge { get => Model.Badge; set { Model.Badge = value; Raise(); Raise(nameof(HasBadge)); } }
    public string Tone => Model.Tone;
    public bool HasBadge => !string.IsNullOrEmpty(Model.Badge);
    public string Status => Model.Status;
    public string StatusTone => Model.StatusTone;
    public bool HasStatus => !string.IsNullOrEmpty(Model.Status);
    public void RefreshStatus() { Raise(nameof(Status)); Raise(nameof(StatusTone)); Raise(nameof(HasStatus)); }
    public bool IsPreset => Model.Preset != null;
    public bool HasBox => !Model.InfoOnly && !Category.IsSettings;
    public string CategoryName => Category.Name;
    private bool _showCat;
    /// <summary>U rezultatima pretrage uz stavku piše kategorija.</summary>
    public bool ShowCategory { get => _showCat; set => Set(ref _showCat, value); }

    private bool _checked;
    public bool IsChecked { get => _checked; set { if (Set(ref _checked, value)) Raise(nameof(ChoiceText)); } }

    private bool _focused;
    public bool IsFocused { get => _focused; set => Set(ref _focused, value); }

    public ObservableCollection<ChoiceViewModel> Choices { get; private set; }
    public bool HasChoices => Choices != null && Choices.Count > 0;

    private bool _loadingChoices;
    public bool ChoicesLoading { get => _loadingChoices; set => Set(ref _loadingChoices, value); }
    public bool ChoicesRequested { get; set; }

    public ChoiceViewModel SelectedChoice => Choices?.FirstOrDefault(c => c.IsSelected);

    /// <summary>Tekst ispod stavke u srednjem stupcu, npr. „→ Ukloni iz pokretanja“.</summary>
    public string ChoiceText => (IsChecked || Category.IsSettings) && SelectedChoice != null && !Category.IsSettings ? "→ " + SelectedChoice.Label : null;

    public void SetChoices(List<ChoiceModel> list)
    {
        Choices = new ObservableCollection<ChoiceViewModel>((list ?? new()).Select(c => new ChoiceViewModel(c)));
        var def = Choices.FirstOrDefault(c => c.Model.Id == Model.DefaultChoice) ?? Choices.FirstOrDefault();
        if (def != null) def.IsSelected = true;
        Raise(nameof(Choices)); Raise(nameof(HasChoices)); Raise(nameof(ChoiceText));
    }

    public void Select(ChoiceViewModel c)
    {
        if (Choices == null) return;
        foreach (var x in Choices) x.IsSelected = x == c;
        Raise(nameof(ChoiceText)); Raise(nameof(SelectedChoice));
    }

    public void RefreshTone()
    {
        Raise(nameof(Tone)); Raise(nameof(StatusTone));
        if (Choices != null) foreach (var c in Choices) c.RefreshTone();
    }
}

public sealed class SessionViewModel : ObservableObject
{
    public Session Session { get; }
    public int Number { get; }
    public SessionViewModel(Session s, int n) { Session = s; Number = n; }

    public string Title => $"Sesija {Number} · {Text.DateTimeText(Session.When)}";
    public string Sub
    {
        get
        {
            var cats = string.Join(", ", Session.Changes.Select(c => c.Category).Distinct());
            return $"{Session.Changes.Count} {Text.Promjena(Session.Changes.Count)} · {cats}";
        }
    }

    private bool _willUndo;
    public bool WillUndo { get => _willUndo; set { if (Set(ref _willUndo, value)) { Raise(nameof(Badge)); Raise(nameof(Tone)); } } }
    private bool _focused;
    public bool IsFocused { get => _focused; set => Set(ref _focused, value); }

    public string Badge => WillUndo ? "Bit će poništeno" : Session.RestorePoint ? "Ima točku vraćanja" : "Bez točke vraćanja";
    public string Tone => WillUndo ? "bad" : Session.RestorePoint ? "info" : "warn";
    public void RefreshTone() => Raise(nameof(Tone));
}

public sealed class HistoryViewModel
{
    public string Title { get; init; }
    public string Detail { get; init; }
    public string Status { get; init; }
    public string Tone { get; init; }
    /// <summary>Ako postoji, uz redak se prikazuje tipka „Poništi” (jedna promjena iz sesije).</summary>
    public RelayCommand UndoCommand { get; init; }
    public bool CanUndo => UndoCommand != null;
}

/// <summary>Sadržaj trećeg stupca.</summary>
public sealed class InfoViewModel
{
    public string Head { get; init; } = "Što ova promjena radi";
    public string Title { get; init; }
    public string Badge { get; init; }
    public string Tone { get; init; }
    public string What { get; init; }
    public List<FactViewModel> Facts { get; init; } = new();
    public string ChoiceLabel { get; init; }
    public ItemViewModel Item { get; init; }
    public string HistoryLabel { get; init; }
    public List<HistoryViewModel> History { get; init; } = new();
    public string TechLabel { get; init; } = "Tehnički detalji";
    public List<string> Tech { get; init; } = new();
    public string Link { get; init; }
    public string ActionLabel { get; init; }
    public bool HasAction => !string.IsNullOrEmpty(ActionLabel);

    public bool HasBadge => !string.IsNullOrEmpty(Badge);
    public bool HasChoiceArea => Item != null && (Item.HasChoices || Item.ChoicesLoading || Item.Model.LazyChoices);
    public bool HasHistory => History.Count > 0;
    public bool HasTech => Tech.Count > 0;
    public bool HasFacts => Facts.Count > 0;
}
