using System.Collections.Specialized;
using System.Windows;
using CleanWe.ViewModels;

namespace CleanWe;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm;

    static MainWindow()
    {
        // Dodir: kad popis dođe do kraja, Windows inače "povuče" cijeli prozor. To isključujemo.
        EventManager.RegisterClassHandler(typeof(System.Windows.Controls.ScrollViewer), ManipulationBoundaryFeedbackEvent,
            new EventHandler<System.Windows.Input.ManipulationBoundaryFeedbackEventArgs>((_, e) => e.Handled = true));
    }

    public MainWindow()
    {
        InitializeComponent();
        _vm = new MainViewModel();
        DataContext = _vm;

        StateChanged += (_, _) => FixMaximizedFrame();
        SizeChanged += (_, _) => _vm.WindowWidth = ActualWidth;
        Loaded += (_, _) => FixMaximizedFrame();
        _vm.BusyLog.CollectionChanged += OnLogChanged;
        KeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Escape && (_vm.IsConfirmOpen || _vm.IsUndoOpen))
                _vm.CloseDialogsCommand.Execute(null);
        };
    }

    public async Task StartAsync(bool guardMode)
    {
        await _vm.StartupChecksAsync(guardMode);
        // Čuvar: prozor se pokazuje samo ako je Windows vratio neke postavke.
        if (guardMode && _vm.Banner != null && !IsVisible) Show();
    }

    internal MainViewModel ViewModel => _vm;

    public void OnAppearanceChanged() => _vm?.RefreshTones();

    private void OnLogChanged(object sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Add) LogScroll.ScrollToEnd();
    }

    /// <summary>Kod maksimiziranog prozora s WindowChromeom rubovi izlaze izvan zaslona; ovo ih vraća.</summary>
    private void FixMaximizedFrame()
    {
        RootFrame.Margin = WindowState == WindowState.Maximized
            ? new Thickness(SystemParameters.WindowResizeBorderThickness.Left + 2, SystemParameters.WindowResizeBorderThickness.Top + 2,
                            SystemParameters.WindowResizeBorderThickness.Right + 2, SystemParameters.WindowResizeBorderThickness.Bottom + 2)
            : new Thickness(0);
    }

    private void OnMinimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void OnMaximize(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void OnClose(object sender, RoutedEventArgs e) => Close();
}
