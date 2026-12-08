using System.Globalization;
using System.Windows.Controls;

namespace OnlineTestSystem.Wpf.Controls;

public sealed class NumericValidationRule : ValidationRule
{
    public bool Integer { get; set; }
    public double Minimum { get; set; } = double.NegativeInfinity;
    public double Maximum { get; set; } = double.PositiveInfinity;
    public bool MinimumExclusive { get; set; }
    public bool MaximumExclusive { get; set; }

    public override ValidationResult Validate(object value, CultureInfo cultureInfo)
    {
        string text = (value as string)?.Trim() ?? value?.ToString()?.Trim() ?? string.Empty;
        if (text.Length == 0)
            return Invalid("ValNumericRequired", "Enter a number.");

        if (Integer)
        {
            if (!int.TryParse(text, NumberStyles.Integer, cultureInfo, out int integer)
                && !int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out integer))
            {
                return Invalid("ValNumericInteger", "Enter a whole number.");
            }
            return ValidateRange(integer, cultureInfo);
        }

        if ((!double.TryParse(text, NumberStyles.Float, cultureInfo, out double number)
             && !double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out number))
            || !double.IsFinite(number))
        {
            return Invalid("ValNumericRequired", "Enter a valid number.");
        }

        return ValidateRange(number, cultureInfo);
    }

    private ValidationResult ValidateRange(double number, CultureInfo cultureInfo)
    {
        if ((MinimumExclusive && number <= Minimum) || (!MinimumExclusive && number < Minimum))
        {
            return Invalid(
                MinimumExclusive ? "ValNumericGreaterThan" : "ValNumericAtLeast",
                MinimumExclusive ? "Value must be greater than {0}." : "Value must be at least {0}.",
                Format(Minimum, cultureInfo));
        }

        if ((MaximumExclusive && number >= Maximum) || (!MaximumExclusive && number > Maximum))
        {
            return Invalid(
                MaximumExclusive ? "ValNumericLessThan" : "ValNumericAtMost",
                MaximumExclusive ? "Value must be less than {0}." : "Value must be at most {0}.",
                Format(Maximum, cultureInfo));
        }

        return ValidationResult.ValidResult;
    }

    private static ValidationResult Invalid(string key, string fallback, params object[] args)
        => args.Length == 0
            ? new ValidationResult(false, Loc.T(key, fallback))
            : new ValidationResult(false, Loc.F(key, fallback, args));

    private static string Format(double value, CultureInfo culture)
        => value.ToString("0.###", culture);
}
