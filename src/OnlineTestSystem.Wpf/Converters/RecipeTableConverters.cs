using System.Globalization;
using System.Windows;
using System.Windows.Data;
using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Wpf.Converters;

public sealed class RecipeTableSummaryConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not VacuumModelSetting model) return string.Empty;

        return (parameter as string) switch
        {
            "Steps" => BuildSteps(model),
            "FlowUnit" => model.UnitIsLiterPerSec ? "L/s" : "m³/min",
            "Barcode" => Loc.T(
                model.UseBarcode ? "RecipeValueEnabled" : "RecipeValueDisabled",
                model.UseBarcode ? "Enabled" : "Disabled"),
            "Calibration" => string.IsNullOrWhiteSpace(model.CalibrationProfileKey)
                ? Loc.T("RecipeCalibrationAuto", "Auto")
                : model.CalibrationProfileKey,
            _ => string.Empty
        };
    }

    private static string BuildSteps(VacuumModelSetting model)
    {
        var steps = new List<string>(5);
        if (model.EnableOpenTest) steps.Add(Loc.T("RecipeStepOpenShort", "Open"));
        if (model.EnableEta1Test) steps.Add(Loc.T("RecipeStepEta1Short", "Eta 1"));
        if (model.EnableEta2Test) steps.Add(Loc.T("RecipeStepEta2Short", "Eta 2"));
        if (model.EnableEta3Test) steps.Add(Loc.T("RecipeStepEta3Short", "Eta 3"));
        if (model.EnableVacTest) steps.Add(Loc.T("RecipeStepVacShort", "Vacuum"));
        return steps.Count == 0
            ? Loc.T("RecipeStepsNone", "None")
            : string.Join(" / ", steps);
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

public sealed class StringEqualsConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        if (values.Length < 2
            || values[0] == null || values[0] == DependencyProperty.UnsetValue
            || values[1] == null || values[1] == DependencyProperty.UnsetValue)
            return false;

        return string.Equals(
            values[0]?.ToString(),
            values[1]?.ToString(),
            StringComparison.OrdinalIgnoreCase);
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
