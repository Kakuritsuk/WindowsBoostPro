using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using WindowsBoostPro.Core.Services;

namespace WindowsBoostPro.App.Converters;

public sealed class BoolToVisibilityConverter : IValueConverter
{
    public bool Invert { get; set; }
    public object Convert(object value, Type t, object p, CultureInfo c)
    {
        var b = value is bool v && v;
        if (Invert) b = !b;
        return b ? Visibility.Visible : Visibility.Collapsed;
    }
    public object ConvertBack(object value, Type t, object p, CultureInfo c) => value is Visibility v && v == Visibility.Visible ^ Invert;
}

public sealed class NullToVisibilityConverter : IValueConverter
{
    public bool Invert { get; set; }
    public object Convert(object? value, Type t, object p, CultureInfo c)
    {
        var has = value is not null && (value is not string s || s.Length > 0) && (value is not int i || i > 0);
        if (Invert) has = !has;
        return has ? Visibility.Visible : Visibility.Collapsed;
    }
    public object ConvertBack(object value, Type t, object p, CultureInfo c) => Binding.DoNothing;
}

public sealed class InverseBoolConverter : IValueConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c) => !(value is bool b && b);
    public object ConvertBack(object value, Type t, object p, CultureInfo c) => !(value is bool b && b);
}

/// <summary>Converte uma porcentagem em cor: verde (baixo), âmbar (médio), vermelho (alto).</summary>
public sealed class PercentToBrushConverter : IValueConverter
{
    public double Warn { get; set; } = 70;
    public double Danger { get; set; } = 90;
    public bool Inverse { get; set; }
    public object Convert(object value, Type t, object p, CultureInfo c)
    {
        var v = value is double d ? d : value is int i ? i : 0;
        string key;
        if (!Inverse) key = v >= Danger ? "DangerBrush" : v >= Warn ? "WarningBrush" : "AccentBrush";
        else key = v <= Danger ? "DangerBrush" : v <= Warn ? "WarningBrush" : "SuccessBrush";
        return Application.Current.FindResource(key);
    }
    public object ConvertBack(object value, Type t, object p, CultureInfo c) => Binding.DoNothing;
}

public sealed class SafetyToBrushConverter : IValueConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c) => Application.Current.FindResource(value switch
    {
        SafetyLevel.Seguro => "SuccessBrush",
        SafetyLevel.Moderado => "WarningBrush",
        SafetyLevel.Avancado => "DangerBrush",
        _ => "Accent3Brush",
    });
    public object ConvertBack(object value, Type t, object p, CultureInfo c) => Binding.DoNothing;
}

public sealed class DiagStatusToBrushConverter : IValueConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c) => Application.Current.FindResource(value switch
    {
        DiagStatus.Ok => "SuccessBrush",
        DiagStatus.Warning => "WarningBrush",
        DiagStatus.Fail => "DangerBrush",
        _ => "Accent3Brush",
    });
    public object ConvertBack(object value, Type t, object p, CultureInfo c) => Binding.DoNothing;
}

public sealed class DiagStatusToGlyphConverter : IValueConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c) => value switch
    {
        DiagStatus.Ok => "",
        DiagStatus.Warning => "",
        DiagStatus.Fail => "",
        _ => "",
    };
    public object ConvertBack(object value, Type t, object p, CultureInfo c) => Binding.DoNothing;
}

public sealed class ToastKindToBrushConverter : IValueConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c) => Application.Current.FindResource(value?.ToString() switch
    {
        "Success" => "SuccessBrush",
        "Warning" => "WarningBrush",
        "Error" => "DangerBrush",
        _ => "AccentBrush",
    });
    public object ConvertBack(object value, Type t, object p, CultureInfo c) => Binding.DoNothing;
}

public sealed class RecStatusToBrushConverter : IValueConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c) => Application.Current.FindResource(value switch
    {
        RecStatus.Done => "SuccessBrush",
        RecStatus.Failed => "DangerBrush",
        RecStatus.Applying => "AccentBrush",
        _ => "TextDimBrush",
    });
    public object ConvertBack(object value, Type t, object p, CultureInfo c) => Binding.DoNothing;
}

/// <summary>Largura proporcional (valor 0–100 × largura do contêiner) para barras simples.</summary>
public sealed class PercentWidthConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type t, object p, CultureInfo c)
    {
        if (values.Length < 2 || values[0] is not double v || values[1] is not double w) return 0d;
        return Math.Max(0, Math.Clamp(v, 0, 100) / 100 * w);
    }
    public object[] ConvertBack(object value, Type[] t, object p, CultureInfo c) => throw new NotSupportedException();
}

public sealed class EqualsConverter : IValueConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c) => string.Equals(value?.ToString(), p?.ToString(), StringComparison.OrdinalIgnoreCase);
    public object ConvertBack(object value, Type t, object p, CultureInfo c) => value is true ? p : Binding.DoNothing;
}
