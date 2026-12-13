namespace CleanWe.Core;

public sealed class BenchSnapshot
{
    public DateTime When { get; set; }
    public double BootSeconds { get; set; }
    public double RamUsedGb { get; set; }
    public int Processes { get; set; }
}

public sealed class AppSettings
{
    public string Theme { get; set; } = "system";      // system | light | dark
    public string Scale { get; set; } = "auto";        // auto | 100 | 125 | 150
    public string Accent { get; set; } = "#E95420";
    public string AutoRestorePoint { get; set; } = "ask"; // ask | always | never
    public string Updates { get; set; } = "start";     // start | week | never
    public DateTime LastUpdateCheck { get; set; }
    public string LocalDriverFolder { get; set; }
    public string DriverSource { get; set; } = "catalog"; // catalog | local
    public bool ShowAllDevices { get; set; }
    public List<string> AppPowerPaths { get; set; } = new();
    public BenchSnapshot Baseline { get; set; }

    private static AppSettings _current;
    public static AppSettings Current => _current ??= Json.Load<AppSettings>(Paths.SettingsFile);
    public static void Save() => Json.Save(Paths.SettingsFile, Current);
}
