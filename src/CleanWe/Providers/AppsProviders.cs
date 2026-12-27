using System.Diagnostics;
using CleanWe.Core;
using Microsoft.Win32;

namespace CleanWe.Providers;

/// <summary>Način rada (GPU, štednja energije, prioritet) za pojedine programe.</summary>
public sealed class AppPowerProvider : ICategoryProvider
{
    public string Id => "apppower";
    public string Name => "Performanse aplikacija";
    public string Group => "Sustav";
    public string Icon => "M5 18h14M7 18V9M12 18V5M17 18v-6";
    public string Description => "Svakom programu ili igri dodijelite način rada. Windows tada tom programu daje snažniju grafičku karticu, ne usporava ga zbog štednje energije i daje mu prednost na procesoru. Programe dodajete tipkom „Dodaj program…”.";

    private const string GpuKey = @"HKCU\Software\Microsoft\DirectX\UserGpuPreferences";
    private const string Ifeo = @"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options";

    private static readonly List<ChoiceModel> Modes = new()
    {
        new() { Id = "eco", Label = "Štedljivo", Sub = "Integrirana grafika, Windows smije štedjeti energiju." },
        new() { Id = "std", Label = "Standardno", Sub = "Windows sam odlučuje." },
        new() { Id = "high", Label = "Visoke performanse", Sub = "Snažnija grafička kartica i bez usporavanja zbog štednje energije." },
        new() { Id = "max", Label = "Maksimalno", Sub = "Kao Visoke performanse, uz visoki prioritet na procesoru.", Badge = "Za igre", Tone = "ok" }
    };

    public Task<List<ItemModel>> LoadAsync() => Task.Run(() =>
    {
        var paths = new HashSet<string>(AppSettings.Current.AppPowerPaths, StringComparer.OrdinalIgnoreCase);
        try
        {
            using var k = Reg.Open(GpuKey);
            if (k != null) foreach (var n in k.GetValueNames()) if (n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) paths.Add(n);
        }
        catch { }
        return paths.Where(File.Exists).Select(p =>
        {
            var mode = CurrentMode(p);
            var label = Modes.First(m => m.Id == mode).Label;
            string title;
            try { title = FileVersionInfo.GetVersionInfo(p).FileDescription; } catch { title = null; }
            if (string.IsNullOrWhiteSpace(title)) title = Path.GetFileNameWithoutExtension(p);
            return new ItemModel
            {
                Id = "pw:" + p, Title = title, Sub = p, Status = label, StatusTone = mode is "high" or "max" ? "ok" : "neutral", StatusDetail = $"Trenutni način rada: {label}",
                What = $"Program trenutno radi u načinu „{label}”. Odaberite novi način i kliknite Primijeni.",
                Facts = new() { new[] { "Trenutno", label }, new[] { "Datoteka", Path.GetFileName(p) } },
                Tech = new() { GpuKey, "GpuPreference=2;", $"powercfg /powerthrottling disable /path \"{p}\"", $"IFEO\\{Path.GetFileName(p)}\\PerfOptions  CpuPriorityClass = 3" },
                ChoiceLabel = "Način rada", Choices = Modes, DefaultChoice = mode is "std" or "eco" ? "high" : mode, Tag = p
            };
        }).OrderBy(i => i.Title).ToList();
    });

    private static string CurrentMode(string path)
    {
        var gpu = Reg.Get(GpuKey, path) as string ?? "";
        var prio = Reg.Get($@"{Ifeo}\{Path.GetFileName(path)}\PerfOptions", "CpuPriorityClass");
        if (gpu.Contains("GpuPreference=2") && prio is int p && p == 3) return "max";
        if (gpu.Contains("GpuPreference=2")) return "high";
        if (gpu.Contains("GpuPreference=1")) return "eco";
        return "std";
    }

    public static void AddProgram(string path)
    {
        if (!AppSettings.Current.AppPowerPaths.Contains(path, StringComparer.OrdinalIgnoreCase))
        {
            AppSettings.Current.AppPowerPaths.Add(path);
            AppSettings.Save();
        }
    }

    public async Task ApplyAsync(ItemModel item, ChoiceModel choice, Recorder rec)
    {
        var path = (string)item.Tag;
        var mode = choice?.Id ?? item.DefaultChoice;
        var exe = Path.GetFileName(path);
        var perf = $@"{Ifeo}\{exe}\PerfOptions";

        switch (mode)
        {
            case "eco": rec.SetValue(GpuKey, path, RegistryValueKind.String, "GpuPreference=1;"); break;
            case "std": rec.DeleteValue(GpuKey, path); break;
            default: rec.SetValue(GpuKey, path, RegistryValueKind.String, "GpuPreference=2;"); break;
        }

        if (mode is "high" or "max")
        {
            await Proc.CmdAsync($"powercfg /powerthrottling disable /path \"{path}\"", 30);
            rec.UndoCommand($"powercfg /powerthrottling reset /path \"{path}\"");
        }
        else
        {
            await Proc.CmdAsync($"powercfg /powerthrottling reset /path \"{path}\"", 30);
        }

        if (mode == "max") rec.SetValue(perf, "CpuPriorityClass", RegistryValueKind.DWord, 3);
        else rec.DeleteValue(perf, "CpuPriorityClass");

        rec.Say($"  {item.Title} → {Modes.First(m => m.Id == mode).Label}");
        AddProgram(path);
    }
}
