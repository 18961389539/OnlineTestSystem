using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;

namespace OnlineTestSystem.Tests;

public class BarcodeValidationTests
{
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("SN\n001")]
    public void IsValid_RejectsEmptyOrControlCharacters(string barcode)
    {
        Assert.False(BarcodeValidation.IsValid(new VacuumModelSetting(), barcode));
    }

    [Fact]
    public void IsValid_RejectsOverlongBarcode()
    {
        Assert.False(BarcodeValidation.IsValid(new VacuumModelSetting(), new string('A', 65)));
    }

    [Fact]
    public void IsValid_EnforcesBarcodePattern()
    {
        var model = new VacuumModelSetting { BarcodePattern = "^SN\\d{4}$" };

        Assert.True(BarcodeValidation.IsValid(model, "SN1234"));
        Assert.False(BarcodeValidation.IsValid(model, "SN12"));
        Assert.False(BarcodeValidation.IsValid(model, "sn1234"));
    }

    [Fact]
    public void IsValid_RequiresBothPatternAndMatchRule()
    {
        var model = new VacuumModelSetting
        {
            BarcodePattern = "^SN[0-9A-Za-z]+$",
            BarcodeMatchEnabled = true,
            BarcodeMatchText = "love"
        };

        Assert.True(BarcodeValidation.IsValid(model, "SNILOVEYOU2026"));
        Assert.False(BarcodeValidation.IsValid(model, "SN2026"));        // 缺必含子串
        Assert.False(BarcodeValidation.IsValid(model, "SN-love-2026"));  // 缺正则允许字符
    }

    [Fact]
    public void IsValid_TrimsSurroundingWhitespace()
    {
        var model = new VacuumModelSetting { BarcodePattern = "^SN\\d{4}$" };

        Assert.True(BarcodeValidation.IsValid(model, "  SN1234  "));
    }
}
