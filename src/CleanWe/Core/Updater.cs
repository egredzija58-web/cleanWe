using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Win32;

namespace CleanWe.Core;

public sealed class UpdateInfo
{
    public Version Version { get; set; }
    public string Tag { get; set; }
    public string ExeUrl { get; set; }
    public string ShaUrl { get; set; }
    public string Notes { get; set; }
}

/// <summary>Online ažuriranje preko GitHub Releases (egredzija58-web/cleanWe).</summary>
public static class Updater
{
    public const string Repo = "egredzija58-web/cleanWe";
    public static Version Current => typeof(Updater).Assembly.GetName().Version ?? new Version(1, 0, 0);

    private static HttpClient Client()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("cleanWe/" + Current);
        h.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return h;
    }

    /// <param name="force">Vrati zadnju objavljenu verziju i ako nije novija od trenutne.</param>
    public static async Task<UpdateInfo> CheckAsync(bool force = false)
    {
        using var h = Client();
        var json = await h.GetStringAsync($"https://api.github.com/repos/{Repo}/releases/latest");
        using var doc = JsonDocument.Parse(json);
        var tag = doc.RootElement.GetProperty("tag_name").GetString() ?? "";
        if (!Version.TryParse(tag.TrimStart('v', 'V'), out var v)) return null;
        var info = new UpdateInfo { Version = v, Tag = tag, Notes = doc.RootElement.TryGetProperty("body", out var b) ? b.GetString() : "" };
        foreach (var a in doc.RootElement.GetProperty("assets").EnumerateArray())
        {
            var name = a.GetProperty("name").GetString();
            var url = a.GetProperty("browser_download_url").GetString();
            if (name.Equals("cleanWe.exe", StringComparison.OrdinalIgnoreCase)) info.ExeUrl = url;
            if (name.Equals("cleanWe.exe.sha256", StringComparison.OrdinalIgnoreCase)) info.ShaUrl = url;
        }
        AppSettings.Current.LastUpdateCheck = DateTime.Now;
        AppSettings.Save();
        return info.ExeUrl != null && (force || v > Normalize(Current)) ? info : null;
    }

    public static bool IsNewer(UpdateInfo i) => i != null && i.Version > Normalize(Current);

    private static Version Normalize(Version v) => new(v.Major, v.Minor, Math.Max(0, v.Build));

    public static bool ShouldCheckNow()
    {
        var s = AppSettings.Current;
        return s.Updates switch
        {
            "never" => false,
            "week" => (DateTime.Now - s.LastUpdateCheck).TotalDays >= 7,
            _ => true
        };
    }

    /// <summary>Preuzme novu verziju, provjeri SHA-256 i zamijeni program nakon izlaska.</summary>
    public static async Task InstallAsync(UpdateInfo info, Action<string> say)
    {
        using var h = Client();
        var tmp = Path.Combine(Path.GetTempPath(), "cleanWe-update.exe");
        say("Preuzimam novu verziju…");
        await using (var s = await h.GetStreamAsync(info.ExeUrl))
        await using (var f = File.Create(tmp))
            await s.CopyToAsync(f);

        if (info.ShaUrl != null)
        {
            var expected = (await h.GetStringAsync(info.ShaUrl)).Trim().Split(' ')[0].ToLowerInvariant();
            await using var f = File.OpenRead(tmp);
            var actual = Convert.ToHexString(await SHA256.HashDataAsync(f)).ToLowerInvariant();
            if (actual != expected) throw new Exception("Provjera SHA-256 nije uspjela. Ažuriranje je prekinuto.");
        }

        var exe = Paths.ExePath;
        var script = Path.Combine(Path.GetTempPath(), "cleanWe-update.cmd");
        File.WriteAllText(script,
            "@echo off\r\n" +
            $"timeout /t 2 /nobreak >nul\r\n" +
            // stara verzija se briše (prepisuje novom), pa se nova pokreće
            $":retry\r\ndel /f /q \"{exe}\" >nul 2>&1\r\nif exist \"{exe}\" (timeout /t 1 /nobreak >nul & goto retry)\r\n" +
            $"move /y \"{tmp}\" \"{exe}\" >nul\r\n" +
            $"start \"\" \"{exe}\"\r\ndel \"%~f0\"\r\n");
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c \"{script}\"") { CreateNoWindow = true, UseShellExecute = false });
        say("Ponovno pokrećem cleanWe…");
        System.Windows.Application.Current.Shutdown();
    }
}

/// <summary>Čuvar postavki: provjerava je li Windows vratio postavke, servise ili aplikacije koje je cleanWe promijenio.</summary>
public static class Guard
{
    public sealed record Drift(Session Session, SessionChange Change, UndoStep Value, string Description);

    public static async Task<List<Drift>> CheckAsync()
    {
        var list = new List<Drift>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var appx = new List<(Session, SessionChange, UndoStep)>();

        // Sesije idu od najnovije: ako je novija sesija mijenjala istu stvar, gleda se samo ona.
        foreach (var s in SessionStore.LoadActive())
            foreach (var c in s.Changes)
                foreach (var a in c.Applied)
                {
                    if (!seen.Add(a.Type + "|" + a.Path + "|" + a.Name)) continue;
                    switch (a.Type)
                    {
                        case "RegValue":
                            var kind = Enum.TryParse<RegistryValueKind>(a.Kind, out var k) ? k : RegistryValueKind.DWord;
                            if (!Reg.Matches(a.Path, a.Name, a.Value, kind))
                                list.Add(new Drift(s, c, a, $"{c.Category} › {c.Title}: vrijednost {a.Path}\\{(string.IsNullOrEmpty(a.Name) ? "(zadano)" : a.Name)} je vraćena"));
                            break;
                        case "Service":
                            var start = Reg.Get($@"HKLM\SYSTEM\CurrentControlSet\Services\{a.Name}", "Start");
                            var want = a.Value switch { "disabled" => 4, "demand" => 3, "auto" or "delayed-auto" => 2, _ => -1 };
                            if (start is int st && want > 0 && st != want && !(want == 3 && st == 4))
                                list.Add(new Drift(s, c, a, $"{c.Category} › {c.Title}: servis {a.Name} je ponovno uključen"));
                            break;
                        case "Appx":
                            appx.Add((s, c, a));
                            break;
                    }
                }

        if (appx.Count > 0)
        {
            var names = string.Join(",", appx.Select(x => Proc.Quote(x.Item3.Name)).Distinct());
            var r = await Proc.PowerShellAsync("$n=@(" + names + "); Get-AppxPackage -AllUsers -ErrorAction SilentlyContinue | Where-Object { $n -contains $_.Name } | ForEach-Object { $_.Name }", 120);
            var back = r.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var (s, c, a) in appx.Where(x => back.Contains(x.Item3.Name)))
                list.Add(new Drift(s, c, a, $"{c.Category} › {c.Title}: aplikacija {a.Name} je ponovno instalirana"));
        }
        return list;
    }

    public static async Task ReapplyAsync(IEnumerable<Drift> drifts, Action<string> say)
    {
        var appx = new List<string>();
        foreach (var d in drifts)
        {
            try
            {
                switch (d.Value.Type)
                {
                    case "RegValue":
                    {
                        var (hive, sub) = Reg.Split(d.Value.Path);
                        using var root = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
                        using var k = root.CreateSubKey(sub, true);
                        var kind = Enum.Parse<RegistryValueKind>(d.Value.Kind);
                        k.SetValue(d.Value.Name, Reg.Deserialize(d.Value.Value, kind), kind);
                        say("  ✓ " + d.Description.Replace(" je vraćena", " ponovno postavljena"));
                        break;
                    }
                    case "Service":
                        await Proc.CmdAsync($"sc config \"{d.Value.Name}\" start= {d.Value.Value}", 60);
                        say($"  ✓ Servis {d.Value.Name} ponovno postavljen");
                        break;
                    case "Appx":
                        appx.Add(d.Value.Name);
                        break;
                }
            }
            catch (Exception ex) { Log.Error("Guard.Reapply", ex); say("  ⚠ " + ex.Message); }
        }
        if (appx.Count > 0)
        {
            var list = string.Join(",", appx.Distinct().Select(Proc.Quote));
            await Proc.PowerShellAsync("foreach ($n in @(" + list + ")) { Get-AppxPackage -AllUsers -Name $n -ErrorAction SilentlyContinue | ForEach-Object { try { Remove-AppxPackage -Package $_.PackageFullName -AllUsers -ErrorAction Stop } catch { Remove-AppxPackage -Package $_.PackageFullName -ErrorAction SilentlyContinue } } }", 900);
            foreach (var a in appx.Distinct()) say($"  ✓ Aplikacija {a} ponovno uklonjena");
        }
    }
}
