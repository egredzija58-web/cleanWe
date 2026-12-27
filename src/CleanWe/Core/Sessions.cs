using Microsoft.Win32;

namespace CleanWe.Core;

/// <summary>
/// Jedan korak za poništavanje. Spremljen je u sesiji i izvršava se obrnutim redom.
/// Type: RegValue, RegDeleteKey, Command, PowerShell, Note.
/// </summary>
public sealed class UndoStep
{
    public string Type { get; set; }
    public string Path { get; set; }
    public string Name { get; set; }
    public string Kind { get; set; }
    public string Value { get; set; }
    public bool Existed { get; set; }
    public string Command { get; set; }
    public string Note { get; set; }
}

public sealed class SessionChange
{
    public string Category { get; set; }
    public string Title { get; set; }
    public bool Reversible { get; set; } = true;
    public string ItemId { get; set; }
    public List<UndoStep> Undo { get; set; } = new();
    /// <summary>Vrijednosti registra koje je promjena postavila (za Čuvar postavki).</summary>
    public List<UndoStep> Applied { get; set; } = new();
}

public sealed class Session
{
    public string Id { get; set; } = DateTime.Now.ToString("yyyyMMdd-HHmmss");
    public DateTime When { get; set; } = DateTime.Now;
    public bool RestorePoint { get; set; }
    public bool Undone { get; set; }
    public List<SessionChange> Changes { get; set; } = new();
    public string FilePath => System.IO.Path.Combine(Paths.Sessions, Id + ".json");
}

public static class SessionStore
{
    /// <summary>Sesije od najnovije prema najstarijoj (samo one koje još nisu poništene).</summary>
    public static List<Session> LoadActive()
    {
        var list = new List<Session>();
        foreach (var f in Directory.GetFiles(Paths.Sessions, "*.json"))
        {
            var s = Json.Load<Session>(f);
            if (s.Changes.Count > 0 && !s.Undone) list.Add(s);
        }
        return list.OrderByDescending(s => s.When).ToList();
    }

    public static void Save(Session s)
    {
        if (File.Exists(s.FilePath)) s.Id += "-" + Guid.NewGuid().ToString("N")[..4];
        Json.Save(s.FilePath, s);
    }

    public static void MarkUndone(Session s)
    {
        s.Undone = true;
        Json.Save(s.FilePath, s);
    }
}

/// <summary>Bilježi što se mijenja kako bi se moglo poništiti.</summary>
public sealed class Recorder
{
    public SessionChange Change { get; }
    public Action<string> Progress { get; }
    public bool NeedsExplorerRestart { get; set; }

    public Recorder(SessionChange change, Action<string> progress)
    {
        Change = change;
        Progress = progress ?? (_ => { });
    }

    public void Say(string line) => Progress(line);

    public void AddUndo(UndoStep step) => Change.Undo.Add(step);
    public void UndoCommand(string cmd) => AddUndo(new UndoStep { Type = "Command", Command = cmd });
    public void UndoPowerShell(string ps) => AddUndo(new UndoStep { Type = "PowerShell", Command = ps });
    public void NotReversible(string note)
    {
        Change.Reversible = false;
        AddUndo(new UndoStep { Type = "Note", Note = note });
    }

    // ---------- Registar ----------

    public void SetValue(string path, string name, RegistryValueKind kind, object value)
    {
        var (hive, sub) = Reg.Split(path);
        using var root = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);

        // Ako ključ ne postoji, zapamti najviši ključ koji ćemo stvoriti → kod poništavanja ga brišemo.
        var parts = sub.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        string created = null;
        for (int i = 1; i <= parts.Length; i++)
        {
            var p = string.Join('\\', parts.Take(i));
            using var k = root.OpenSubKey(p);
            if (k == null) { created = p; break; }
        }

        using var key = root.CreateSubKey(sub, true);
        if (created != null)
        {
            AddUndo(new UndoStep { Type = "RegDeleteKey", Path = Reg.Join(hive, created) });
        }
        else
        {
            var old = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            if (old == null)
                AddUndo(new UndoStep { Type = "RegValue", Path = path, Name = name, Existed = false });
            else
                AddUndo(new UndoStep { Type = "RegValue", Path = path, Name = name, Existed = true, Kind = key.GetValueKind(name).ToString(), Value = Reg.Serialize(old, key.GetValueKind(name)) });
        }
        key.SetValue(name, value, kind);
        Change.Applied.Add(new UndoStep { Type = "RegValue", Path = path, Name = name, Kind = kind.ToString(), Value = Reg.Serialize(value, kind), Existed = true });
    }

    public void DeleteValue(string path, string name)
    {
        var (hive, sub) = Reg.Split(path);
        using var root = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
        using var key = root.OpenSubKey(sub, true);
        var old = key?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        if (old == null) return;
        var kind = key.GetValueKind(name);
        AddUndo(new UndoStep { Type = "RegValue", Path = path, Name = name, Existed = true, Kind = kind.ToString(), Value = Reg.Serialize(old, kind) });
        key.DeleteValue(name, false);
    }
}

public static class Reg
{
    public static (RegistryHive, string) Split(string path)
    {
        var i = path.IndexOf('\\');
        var h = i < 0 ? path : path[..i];
        var sub = i < 0 ? "" : path[(i + 1)..];
        var hive = h.ToUpperInvariant() switch
        {
            "HKLM" or "HKEY_LOCAL_MACHINE" => RegistryHive.LocalMachine,
            "HKCU" or "HKEY_CURRENT_USER" => RegistryHive.CurrentUser,
            "HKCR" or "HKEY_CLASSES_ROOT" => RegistryHive.ClassesRoot,
            "HKU" or "HKEY_USERS" => RegistryHive.Users,
            _ => throw new ArgumentException("Nepoznata grana registra: " + h)
        };
        return (hive, sub);
    }

    public static string Join(RegistryHive hive, string sub) => hive switch
    {
        RegistryHive.LocalMachine => "HKLM",
        RegistryHive.CurrentUser => "HKCU",
        RegistryHive.ClassesRoot => "HKCR",
        RegistryHive.Users => "HKU",
        _ => hive.ToString()
    } + "\\" + sub;

    public static RegistryKey Open(string path, bool write = false)
    {
        var (hive, sub) = Split(path);
        using var root = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
        return root.OpenSubKey(sub, write);
    }

    public static object Get(string path, string name)
    {
        try { using var k = Open(path); return k?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames); }
        catch { return null; }
    }

    public static string Serialize(object v, RegistryValueKind kind) => kind switch
    {
        RegistryValueKind.Binary => Convert.ToBase64String((byte[])v),
        RegistryValueKind.MultiString => string.Join("\u0001", (string[])v),
        RegistryValueKind.DWord => Convert.ToInt32(v).ToString(),
        RegistryValueKind.QWord => Convert.ToInt64(v).ToString(),
        _ => v?.ToString() ?? ""
    };

    public static object Deserialize(string s, RegistryValueKind kind) => kind switch
    {
        RegistryValueKind.Binary => Convert.FromBase64String(s),
        RegistryValueKind.MultiString => s.Split('\u0001'),
        RegistryValueKind.DWord => unchecked((int)long.Parse(s)),
        RegistryValueKind.QWord => long.Parse(s),
        _ => s
    };

    public static RegistryValueKind ParseKind(string k) => (k ?? "DWord").ToLowerInvariant() switch
    {
        "dword" => RegistryValueKind.DWord,
        "qword" => RegistryValueKind.QWord,
        "string" or "sz" => RegistryValueKind.String,
        "expandstring" => RegistryValueKind.ExpandString,
        "binary" => RegistryValueKind.Binary,
        "multistring" => RegistryValueKind.MultiString,
        _ => Enum.TryParse<RegistryValueKind>(k, true, out var r) ? r : RegistryValueKind.DWord
    };

    /// <summary>Uspoređuje trenutnu vrijednost s očekivanom (za Čuvar postavki).</summary>
    public static bool Matches(string path, string name, string expected, RegistryValueKind kind)
    {
        var cur = Get(path, name);
        if (cur == null) return false;
        try { return Serialize(cur, kind) == expected; } catch { return false; }
    }
}

public static class UndoEngine
{
    public static async Task UndoAsync(Session s, Action<string> say)
    {
        foreach (var change in Enumerable.Reverse(s.Changes))
        {
            say($"Vraćam: {change.Title}");
            foreach (var step in Enumerable.Reverse(change.Undo))
            {
                try { await RunAsync(step, say); }
                catch (Exception ex) { Log.Error("Undo", ex); say("  ⚠ " + ex.Message); }
            }
        }
        SessionStore.MarkUndone(s);
    }

    /// <summary>Poništava samo jednu promjenu iz sesije; ostale promjene ostaju.</summary>
    public static async Task UndoChangeAsync(Session s, SessionChange change, Action<string> say)
    {
        say($"Vraćam: {change.Title}");
        foreach (var step in Enumerable.Reverse(change.Undo))
        {
            try { await RunAsync(step, say); }
            catch (Exception ex) { Log.Error("Undo", ex); say("  ⚠ " + ex.Message); }
        }
        s.Changes.Remove(change);
        if (s.Changes.Count == 0) SessionStore.MarkUndone(s);
        else Json.Save(s.FilePath, s);
    }

    private static async Task RunAsync(UndoStep st, Action<string> say)
    {
        switch (st.Type)
        {
            case "RegValue":
            {
                var (hive, sub) = Reg.Split(st.Path);
                using var root = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
                if (st.Existed)
                {
                    using var k = root.CreateSubKey(sub, true);
                    var kind = Enum.Parse<RegistryValueKind>(st.Kind);
                    k.SetValue(st.Name, Reg.Deserialize(st.Value, kind), kind);
                }
                else
                {
                    using var k = root.OpenSubKey(sub, true);
                    k?.DeleteValue(st.Name, false);
                }
                break;
            }
            case "RegDeleteKey":
            {
                var (hive, sub) = Reg.Split(st.Path);
                using var root = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
                root.DeleteSubKeyTree(sub, false);
                break;
            }
            case "Command":
                await Proc.CmdAsync(st.Command, 1800, l => say("  " + l));
                break;
            case "PowerShell":
                await Proc.PowerShellAsync(st.Command, 1800, l => say("  " + l));
                break;
            case "Note":
                say("  ℹ " + st.Note);
                break;
        }
    }
}

/// <summary>Točke vraćanja sustava (System Restore).</summary>
public static class RestorePoints
{
    public static async Task<bool> CreateAsync(string description, Action<string> say)
    {
        say("Stvaram točku vraćanja sustava…");
        // Windows po zadanom dopušta jednu točku u 24 h; privremeno to isključujemo.
        const string key = @"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\SystemRestore";
        var old = Reg.Get(key, "SystemRestorePointCreationFrequency");
        try
        {
            using (var k = Registry.LocalMachine.CreateSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\SystemRestore", true))
                k.SetValue("SystemRestorePointCreationFrequency", 0, RegistryValueKind.DWord);

            var r = await Proc.PowerShellAsync(
                "try { Enable-ComputerRestore -Drive \"$env:SystemDrive\\\" -ErrorAction SilentlyContinue } catch {}; " +
                $"Checkpoint-Computer -Description {Proc.Quote(description)} -RestorePointType MODIFY_SETTINGS -ErrorAction Stop; 'OK'", 600);
            var ok = r.Output.Contains("OK");
            say(ok ? "Točka vraćanja je napravljena." : "⚠ Točka vraćanja nije napravljena: " + r.Output.Trim());
            return ok;
        }
        finally
        {
            using var k = Registry.LocalMachine.CreateSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\SystemRestore", true);
            if (old == null) k.DeleteValue("SystemRestorePointCreationFrequency", false);
            else k.SetValue("SystemRestorePointCreationFrequency", old, RegistryValueKind.DWord);
        }
    }

    public static async Task<DateTime?> LastAsync()
    {
        var r = await Proc.PowerShellAsync(
            "$p = Get-ComputerRestorePoint -ErrorAction SilentlyContinue | Select-Object -Last 1; " +
            "if ($p) { ([Management.ManagementDateTimeConverter]::ToDateTime($p.CreationTime)).ToString('o') }", 60);
        return DateTime.TryParse(r.Output.Trim(), null, System.Globalization.DateTimeStyles.RoundtripKind, out var d) ? d : null;
    }
}
