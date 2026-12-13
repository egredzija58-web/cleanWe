using System.Diagnostics;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CleanWe.Core;

/// <summary>Mape u kojima cleanWe drži svoje podatke.</summary>
public static class Paths
{
    public static string Data => Ensure(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "cleanWe"));
    public static string Sessions => Ensure(Path.Combine(Data, "Sessions"));
    public static string Drivers => Ensure(Path.Combine(Data, "Drivers"));
    public static string Backups => Ensure(Path.Combine(Data, "Backups"));
    public static string Logs => Ensure(Path.Combine(Data, "Logs"));
    public static string SettingsFile => Path.Combine(Data, "settings.json");
    public static string DriverHistoryFile => Path.Combine(Data, "driver-history.json");

    public static string ExePath => Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule!.FileName;

    private static string Ensure(string p) { Directory.CreateDirectory(p); return p; }

    public static string Safe(string s)
    {
        var bad = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder();
        foreach (var c in s) sb.Append(bad.Contains(c) || c == '&' ? '_' : c);
        return sb.ToString();
    }
}

public static class Log
{
    private static readonly object Gate = new();
    private static string FilePath => Path.Combine(Paths.Logs, $"cleanWe-{DateTime.Now:yyyy-MM-dd}.log");

    public static void Write(string msg)
    {
        try
        {
            lock (Gate) File.AppendAllText(FilePath, $"[{DateTime.Now:HH:mm:ss}] {msg}{Environment.NewLine}");
        }
        catch { /* zapisivanje loga nikad ne smije srušiti program */ }
    }

    public static void Error(string where, Exception ex) => Write($"GREŠKA u {where}: {ex}");
}

public static class Json
{
    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static T Load<T>(string path) where T : new()
    {
        try
        {
            if (File.Exists(path)) return JsonSerializer.Deserialize<T>(File.ReadAllText(path), Options) ?? new T();
        }
        catch (Exception ex) { Log.Error($"Json.Load({path})", ex); }
        return new T();
    }

    public static void Save<T>(string path, T value)
    {
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(value, Options));
        File.Move(tmp, path, true);
    }

    public static T Embedded<T>(string name)
    {
        var asm = typeof(Json).Assembly;
        var res = asm.GetManifestResourceNames().First(n => n.EndsWith(name, StringComparison.OrdinalIgnoreCase));
        using var s = asm.GetManifestResourceStream(res)!;
        return JsonSerializer.Deserialize<T>(s, Options)!;
    }
}

public sealed record ProcResult(int ExitCode, string Output)
{
    public bool Ok => ExitCode == 0;
}

/// <summary>Pokretanje vanjskih programa (cmd, PowerShell, pnputil, winget…).</summary>
public static class Proc
{
    public static async Task<ProcResult> RunAsync(string file, string args, int timeoutSec = 600, Action<string> onLine = null, bool hidden = true)
    {
        var psi = new ProcessStartInfo(file, args)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = hidden,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        var sb = new StringBuilder();
        using var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
        void Handle(string line)
        {
            if (line == null) return;
            lock (sb) sb.AppendLine(line);
            onLine?.Invoke(line);
        }
        p.OutputDataReceived += (_, e) => Handle(e.Data);
        p.ErrorDataReceived += (_, e) => Handle(e.Data);
        try
        {
            p.Start();
        }
        catch (Exception ex)
        {
            Log.Error($"Proc.Run {file} {args}", ex);
            return new ProcResult(-1, ex.Message);
        }
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSec));
        try
        {
            await p.WaitForExitAsync(cts.Token);
        }
        catch (OperationCanceledException)
        {
            try { p.Kill(true); } catch { }
            Handle("(prekinuto zbog isteka vremena)");
            return new ProcResult(-2, sb.ToString());
        }
        Log.Write($"> {file} {args} → {p.ExitCode}");
        return new ProcResult(p.ExitCode, sb.ToString());
    }

    public static Task<ProcResult> CmdAsync(string command, int timeoutSec = 600, Action<string> onLine = null)
        => RunAsync(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/d /c chcp 65001 >nul & " + command, timeoutSec, onLine);

    /// <summary>Pokreće Windows PowerShell 5.1 (uvijek prisutan na Windowsu 10/11).</summary>
    public static Task<ProcResult> PowerShellAsync(string script, int timeoutSec = 600, Action<string> onLine = null)
    {
        var full = "$ProgressPreference='SilentlyContinue'; [Console]::OutputEncoding=[Text.Encoding]::UTF8; " + script;
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(full));
        var ps = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
        return RunAsync(ps, $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand {encoded}", timeoutSec, onLine);
    }

    public static string Quote(string s) => "'" + (s ?? "").Replace("'", "''") + "'";

    public static void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) { Log.Error("OpenUrl", ex); }
    }
}

public static class WinInfo
{
    public static int Build => Environment.OSVersion.Version.Build;
    public static bool IsWin11 => Build >= 22000;

    public static string EditionName
    {
        get
        {
            try
            {
                using var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
                var name = k?.GetValue("ProductName") as string ?? "Windows";
                if (IsWin11) name = name.Replace("Windows 10", "Windows 11");
                var disp = k?.GetValue("DisplayVersion") as string;
                return disp != null ? $"{name} · {disp}" : name;
            }
            catch { return "Windows"; }
        }
    }

    public static string EditionId
    {
        get
        {
            try
            {
                using var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
                return k?.GetValue("EditionID") as string ?? "";
            }
            catch { return ""; }
        }
    }

    /// <summary>Samo Enterprise, Education i Server stvarno poštuju AllowTelemetry = 0.</summary>
    public static bool SupportsTelemetryOff
    {
        get
        {
            var e = EditionId;
            return e.StartsWith("Enterprise", StringComparison.OrdinalIgnoreCase)
                || e.StartsWith("Education", StringComparison.OrdinalIgnoreCase)
                || e.StartsWith("Server", StringComparison.OrdinalIgnoreCase)
                || e.StartsWith("IoTEnterprise", StringComparison.OrdinalIgnoreCase);
        }
    }

    public static bool IsAdmin
    {
        get
        {
            using var id = System.Security.Principal.WindowsIdentity.GetCurrent();
            return new System.Security.Principal.WindowsPrincipal(id).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
        }
    }
}

public static class Text
{
    /// <summary>Hrvatski oblik riječi "promjena" uz broj (nominativ).</summary>
    public static string Promjena(int n)
    {
        int a = n % 10, b = n % 100;
        if (a == 1 && b != 11) return "promjena";
        if (a >= 2 && a <= 4 && (b < 10 || b >= 20)) return "promjene";
        return "promjena";
    }

    /// <summary>Akuzativ: "odabrali ste 1 promjenu / 3 promjene / 5 promjena".</summary>
    public static string PromjenuAcc(int n)
    {
        int a = n % 10, b = n % 100;
        if (a == 1 && b != 11) return "promjenu";
        if (a >= 2 && a <= 4 && (b < 10 || b >= 20)) return "promjene";
        return "promjena";
    }

    public static string Sesija(int n)
    {
        int a = n % 10, b = n % 100;
        if (a == 1 && b != 11) return "sesiju";
        if (a >= 2 && a <= 4 && (b < 10 || b >= 20)) return "sesije";
        return "sesija";
    }

    public static string Date(DateTime d) => d.ToString("d. M. yyyy.", System.Globalization.CultureInfo.InvariantCulture);
    public static string DateTimeText(DateTime d)
    {
        var day = d.Date == DateTime.Today ? "Danas" : d.Date == DateTime.Today.AddDays(-1) ? "Jučer" : Date(d);
        return $"{day} u {d:HH:mm}";
    }

    public static string Size(long bytes)
    {
        if (bytes <= 0) return "";
        double v = bytes; string[] u = { "B", "KB", "MB", "GB", "TB" }; int i = 0;
        while (v >= 1024 && i < u.Length - 1) { v /= 1024; i++; }
        return $"{v:0.#} {u[i]}".Replace('.', ',');
    }
}
