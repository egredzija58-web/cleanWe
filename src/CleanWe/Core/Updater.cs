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

    public static async Task<UpdateInfo> CheckAsync()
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
        return info.ExeUrl != null && v > Normalize(Current) ? info : null;
    }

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
            $":retry\r\ncopy /y \"{tmp}\" \"{exe}\" >nul || (timeout /t 1 /nobreak >nul & goto retry)\r\n" +
            $"del \"{tmp}\"\r\nstart \"\" \"{exe}\"\r\ndel \"%~f0\"\r\n");
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c \"{script}\"") { CreateNoWindow = true, UseShellExecute = false });
        say("Ponovno pokrećem cleanWe…");
        System.Windows.Application.Current.Shutdown();
    }
}

/// <summary>Čuvar postavki: provjerava je li Windows vratio vrijednosti registra koje je cleanWe postavio.</summary>
public static class Guard
{
    public sealed record Drift(Session Session, SessionChange Change, UndoStep Value);

    public static List<Drift> Check()
    {
        var list = new List<Drift>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // Sesije idu od najnovije: ako je novija sesija postavila istu vrijednost, gleda se samo ona.
        foreach (var s in SessionStore.LoadActive())
            foreach (var c in s.Changes)
                foreach (var a in c.Applied.Where(a => a.Type == "RegValue"))
                {
                    if (!seen.Add(a.Path + "|" + a.Name)) continue;
                    var kind = Enum.TryParse<RegistryValueKind>(a.Kind, out var k) ? k : RegistryValueKind.DWord;
                    if (!Reg.Matches(a.Path, a.Name, a.Value, kind)) list.Add(new Drift(s, c, a));
                }
        return list;
    }

    public static void Reapply(IEnumerable<Drift> drifts)
    {
        foreach (var d in drifts)
        {
            try
            {
                var (hive, sub) = Reg.Split(d.Value.Path);
                using var root = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
                using var k = root.CreateSubKey(sub, true);
                var kind = Enum.Parse<RegistryValueKind>(d.Value.Kind);
                k.SetValue(d.Value.Name, Reg.Deserialize(d.Value.Value, kind), kind);
            }
            catch (Exception ex) { Log.Error("Guard.Reapply", ex); }
        }
    }
}
