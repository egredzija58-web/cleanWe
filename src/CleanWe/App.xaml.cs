using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using CleanWe.Core;
using Microsoft.Win32;

namespace CleanWe;

public partial class App : Application
{
    public static bool GuardMode { get; private set; }
    public static bool SelfTestMode { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        GuardMode = e.Args.Contains("--guard", StringComparer.OrdinalIgnoreCase);
        var st = Array.FindIndex(e.Args, a => a.Equals("--selftest", StringComparison.OrdinalIgnoreCase));
        SelfTestMode = st >= 0;
        var selfTestDir = st >= 0 && e.Args.Length > st + 1 ? e.Args[st + 1] : Path.Combine(Paths.Data, "SelfTest");

        DispatcherUnhandledException += OnUnhandled;
        AppDomain.CurrentDomain.UnhandledException += (_, a) => Log.Write("Neobrađena greška: " + a.ExceptionObject);
        TaskScheduler.UnobservedTaskException += (_, a) => { Log.Error("Task", a.Exception); a.SetObserved(); };

        if (!WinInfo.IsAdmin && SelfTestMode) { Log.Write("SELFTEST: nema administratorskih prava"); Shutdown(2); return; }
        if (!WinInfo.IsAdmin)
        {
            // Manifest traži administratora, ali za svaki slučaj (npr. pokretanje iz alata koji zaobilazi UAC):
            MessageBox.Show("cleanWe treba administratorska prava. Pokrenite ga ponovno i u UAC prozoru odaberite „Da”.",
                "cleanWe", MessageBoxButton.OK, MessageBoxImage.Warning);
            Shutdown();
            return;
        }

        Log.Write($"cleanWe {Updater.Current} pokrenut na {WinInfo.EditionName} (build {WinInfo.Build}){(GuardMode ? " — čuvar" : "")}");
        ApplyAppearance();
        SystemEvents.UserPreferenceChanged += (_, _) => Dispatcher.BeginInvoke(ApplyAppearance);

        base.OnStartup(e);
        var w = new MainWindow();
        MainWindow = w;
        // U načinu čuvara prozor se prikazuje tek ako je Windows nešto vratio.
        if (SelfTestMode)
        {
            w.Show();
            Dispatcher.BeginInvoke(async () =>
            {
                int fails;
                try { fails = await SelfTest.RunAsync(w, selfTestDir); }
                catch (Exception ex) { Log.Error("SelfTest", ex); File.AppendAllText(Path.Combine(selfTestDir, "report.md"), "\n\nPAD TESTA: " + ex); fails = 99; }
                Shutdown(fails > 0 ? 1 : 0);
            });
            return;
        }
        if (!GuardMode) w.Show();
        _ = w.StartAsync(GuardMode);
    }

    private void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error("UI", e.Exception);
        e.Handled = true;
        if (SelfTestMode) { SelfTest.Errors.Add(e.Exception.ToString()); return; }
        MessageBox.Show("Dogodila se neočekivana greška:\n\n" + e.Exception.Message + "\n\nDetalji su zapisani u " + Paths.Logs,
            "cleanWe", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }

    private static string _loadedTheme = "Themes/Light.xaml";

    public static bool IsDark
    {
        get
        {
            var t = AppSettings.Current.Theme;
            if (t == "dark") return true;
            if (t == "light") return false;
            return Reg.Get(@"HKCU\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme") is int v && v == 0;
        }
    }

    /// <summary>Primjenjuje temu i boju naglaska iz postavki.</summary>
    public static void ApplyAppearance()
    {
        var app = Current;
        if (app == null) return;
        var dicts = app.Resources.MergedDictionaries;
        var theme = IsDark ? "Themes/Dark.xaml" : "Themes/Light.xaml";
        if (_loadedTheme != theme && dicts.Count > 0)
        {
            dicts[0] = new ResourceDictionary { Source = new Uri(theme, UriKind.Relative) };
            _loadedTheme = theme;
        }

        Color accent;
        try { accent = (Color)ColorConverter.ConvertFromString(AppSettings.Current.Accent); }
        catch { accent = Color.FromRgb(0xE9, 0x54, 0x20); }
        app.Resources["Accent"] = new SolidColorBrush(accent);
        app.Resources["AccentTint"] = new SolidColorBrush(Color.FromArgb(0x24, accent.R, accent.G, accent.B));

        if (app.MainWindow is MainWindow mw) mw.OnAppearanceChanged();
    }
}
