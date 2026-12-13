using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;

namespace CleanWe.ViewModels;

public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler PropertyChanged;
    protected void Raise([CallerMemberName] string name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    protected void RaiseAll() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
    protected bool Set<T>(ref T field, T value, [CallerMemberName] string name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Raise(name);
        return true;
    }
}

public sealed class RelayCommand : ICommand
{
    private readonly Action<object> _run;
    private readonly Func<object, bool> _can;
    public RelayCommand(Action<object> run, Func<object, bool> can = null) { _run = run; _can = can; }
    public RelayCommand(Action run) : this(_ => run()) { }
    public event EventHandler CanExecuteChanged { add => CommandManager.RequerySuggested += value; remove => CommandManager.RequerySuggested -= value; }
    public bool CanExecute(object p) => _can?.Invoke(p) ?? true;
    public void Execute(object p) => _run(p);
}

public sealed class BoolToVisibility : IValueConverter
{
    public bool Invert { get; set; }
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        bool b = value switch
        {
            null => false,
            bool v => v,
            string s => !string.IsNullOrEmpty(s),
            int i => i > 0,
            System.Collections.ICollection c => c.Count > 0,
            _ => true
        };
        if (Invert) b = !b;
        return b ? Visibility.Visible : Visibility.Collapsed;
    }
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Ton oznake (ok/warn/bad/info) → boja iz trenutne teme. Parametar: Bg ili Fg.</summary>
public sealed class ToneToBrush : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var tone = value as string ?? "info";
        var key = $"Tone.{tone}.{parameter ?? "Bg"}";
        return Application.Current.TryFindResource(key) as Brush ?? Brushes.Transparent;
    }
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class StringToGeometry : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        try { return string.IsNullOrEmpty(value as string) ? Geometry.Empty : Geometry.Parse((string)value); }
        catch { return Geometry.Empty; }
    }
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class MonoFont : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is true ? new FontFamily("Ubuntu Mono, Cascadia Mono, Consolas") : Application.Current.TryFindResource("UiFont") as FontFamily ?? new FontFamily("Segoe UI");
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
