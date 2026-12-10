using System.IO;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Wpf.Services;
using OnlineTestSystem.Wpf.ViewModels;

namespace OnlineTestSystem.Wpf.Tests;

/// <summary>
/// 「配置错误 → 界面落点」的契约。
/// <para>
/// 核心是第一条：<b>每个错误码都必须有落点</b>。新增抛出点却忘了补映射时，
/// 用户看到"前往修复"点了没反应——这比没有按钮更糟，所以用反射遍历
/// <see cref="ConfigErrorCodes.All"/> 把它变成构建期失败。
/// </para>
/// </summary>
public class ConfigErrorTargetTests
{
    [Fact]
    public void EveryConfigErrorCode_ResolvesToATarget()
    {
        Assert.NotEmpty(ConfigErrorCodes.All);

        foreach (string code in ConfigErrorCodes.All)
        {
            var target = ConfigErrorTarget.Resolve(new TestConfigurationException(code, "probe"));
            Assert.True(target is not null, $"错误码 {code} 没有对应的界面落点，请在 ConfigErrorTarget.Resolve 里补映射。");
            Assert.False(string.IsNullOrWhiteSpace(target!.SectionKey), $"{code} 的落点缺少分区键。");
            Assert.True(Enum.IsDefined(target.Page), $"{code} 指向了未定义的页面枚举值 {target.Page}。");
        }
    }

    [Fact]
    public void AllCodes_AreDistinctTextValues()
    {
        // 常量值重复会让两个语义不同的错误共用一个落点，等于其中一个被静默忽略。
        Assert.Equal(ConfigErrorCodes.All.Count, ConfigErrorCodes.All.Distinct(StringComparer.Ordinal).Count());
    }

    [Theory]
    [InlineData("Open.Power")]      // 分步限值：带点的字段名
    [InlineData("Eta2.Efficiency")]
    [InlineData("QTime")]           // 采样时长：Core 独立字段，界面上长在步骤行里
    [InlineData("OpenHosize")]      // 孔板：同上
    public void FieldLevelErrorsInsideSteps_GoToStepsCard(string field)
    {
        var target = ConfigErrorTarget.Resolve(FieldError(field));

        Assert.NotNull(target);
        Assert.Equal(WorkbenchPage.ModelSettings, target!.Page);
        Assert.Equal(SectionKeys.ModelSteps, target.SectionKey);
        Assert.Equal(field, target.FieldHint);
    }

    [Theory]
    [InlineData("RotateVol")]
    [InlineData("ModelName")]
    [InlineData("CalibrationProfileKey")]
    public void FieldLevelErrorsInBasicCard_GoToBasicCard(string field)
    {
        var target = ConfigErrorTarget.Resolve(FieldError(field));

        Assert.NotNull(target);
        Assert.Equal(SectionKeys.ModelBasic, target!.SectionKey);
    }

    [Theory]
    [InlineData("DcVoltageThreshold")]
    [InlineData("DcSeriesMultiplier")]
    [InlineData("LegacyDivideMaxHBy3")]
    public void CompatibilitySwitches_GoToOutputCard(string field)
    {
        // 这三项是"默认请勿修改"的兼容口径，跳错卡片会让用户去基础区翻半天。
        var target = ConfigErrorTarget.Resolve(FieldError(field));

        Assert.NotNull(target);
        Assert.Equal(SectionKeys.ModelOutput, target!.SectionKey);
    }

    [Fact]
    public void NoSteps_GoesToStepsCard_NotBasicCard()
    {
        var target = ConfigErrorTarget.Resolve(new TestConfigurationException(
            ConfigErrorCodes.NoSteps, "probe", "C3003-B3"));

        Assert.NotNull(target);
        Assert.Equal(WorkbenchPage.ModelSettings, target!.Page);
        Assert.Equal(SectionKeys.ModelSteps, target.SectionKey);
    }

    [Fact]
    public void NoModel_GoesToBasicCard()
    {
        var target = ConfigErrorTarget.Resolve(
            new TestConfigurationException(ConfigErrorCodes.NoModel, "probe"));

        Assert.NotNull(target);
        Assert.Equal(SectionKeys.ModelBasic, target!.SectionKey);
    }

    [Theory]
    [InlineData(ConfigErrorCodes.CalibrationCoefficient)]
    [InlineData(ConfigErrorCodes.ProfileNotFound)]
    [InlineData(ConfigErrorCodes.CalibrationProfilesMissing)]
    public void CalibrationErrors_GoToCalibrationPage(string code)
    {
        var target = ConfigErrorTarget.Resolve(new TestConfigurationException(code, "probe", "Amend3a", "KP2"));

        Assert.NotNull(target);
        Assert.Equal(WorkbenchPage.CalibrationDebug, target!.Page);
        Assert.Equal(SectionKeys.CalibrationProfile, target.SectionKey);
    }

    [Theory]
    [InlineData(ConfigErrorCodes.Schema)]
    [InlineData(ConfigErrorCodes.Empty)]
    [InlineData(ConfigErrorCodes.LabelSize)]
    [InlineData(ConfigErrorCodes.DefaultEnv)]
    public void PackageAndEnvironmentErrors_GoToConfigMaintenance(string code)
    {
        // 环境默认值在界面上没有编辑入口，只能由导入坏包造成，所以落点是导入入口。
        var target = ConfigErrorTarget.Resolve(new TestConfigurationException(code, "probe"));

        Assert.NotNull(target);
        Assert.Equal(WorkbenchPage.SystemSettings, target!.Page);
        Assert.Equal(SectionKeys.SystemPackage, target.SectionKey);
    }

    [Fact]
    public void EngineBusy_StaysOnTestBench()
    {
        // 测试进行中不能换配方：修复动作是在主台等当前测试结束，不是跳去改配方。
        var target = ConfigErrorTarget.Resolve(
            new TestConfigurationException(ConfigErrorCodes.EngineBusy, "probe"));

        Assert.NotNull(target);
        Assert.Equal(WorkbenchPage.TestBench, target!.Page);
        Assert.Equal(SectionKeys.BenchAction, target.SectionKey);
    }

    [Fact]
    public void MissingCode_ReturnsNull_SoUiHidesTheButton()
    {
        // 旧抛出点只有英文 Message，没有可定位信息：宁可不显示按钮，也不要给一个点了没反应的。
        Assert.Null(ConfigErrorTarget.Resolve(new TestConfigurationException("something broke")));
        Assert.Null(ConfigErrorTarget.Resolve(null));
    }

    [Fact]
    public void UnmappedCode_ReturnsNull()
    {
        Assert.Null(ConfigErrorTarget.Resolve(new TestConfigurationException("CfgErrNotARealCode", "probe")));
    }

    [Fact]
    public void SourceHas_NoRawCodeLiterals_OutsideTheCodeTable()
    {
        // 抛出点必须引用常量，否则"码表 → 映射"这条契约可以被人绕过去。
        var root = FindRepositoryRoot();
        if (root is null) return; // 从 NuGet 缓存等脱离仓库的环境跑测试时不判定

        var offenders = new List<string>();
        foreach (string file in Directory.EnumerateFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)) continue;
            if (file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)) continue;
            if (Path.GetFileName(file) is "ConfigErrorCodes.cs" or "ConfigPackageText.cs") continue;

            foreach (string line in File.ReadLines(file))
            {
                if (line.Contains("\"CfgErr", StringComparison.Ordinal))
                    offenders.Add($"{Path.GetFileName(file)}: {line.Trim()}");
            }
        }

        Assert.True(offenders.Count == 0,
            "以下位置仍在写字面量错误码，请改用 ConfigErrorCodes 常量：\n" + string.Join("\n", offenders));
    }

    [Fact]
    public void EverySectionKey_IsAttachedToSomeXamlContainer()
    {
        // 映射表写对了、XAML 里却漏挂（或拼错常量名）时，点「前往修复」会静默失败。
        // 这里静态检查每个分区键都在某个 XAML 上挂过；运行时是否可见由 SectionHighlighterTests 覆盖。
        var root = FindRepositoryRoot();
        if (root is null) return;

        string allXaml = string.Join("\n", Directory
            .EnumerateFiles(Path.Combine(root, "src"), "*.xaml", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Select(File.ReadAllText));

        var fields = typeof(SectionKeys)
            .GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .ToArray();

        Assert.NotEmpty(fields);
        foreach (var field in fields)
        {
            Assert.True(
                allXaml.Contains($"SectionKeys.{field.Name}", StringComparison.Ordinal),
                $"分区键 {field.Name} 没有挂到任何 XAML 容器上，请加 SectionHighlighter.Key=\"{{x:Static services:SectionKeys.{field.Name}}}\"。");
        }
    }

    [Fact]
    public void SectionKeyValues_AreDistinct()
    {
        var values = typeof(SectionKeys)
            .GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .Select(f => (string)f.GetRawConstantValue()!)
            .ToArray();

        Assert.Equal(values.Length, values.Distinct(StringComparer.Ordinal).Count());
    }

    private static TestConfigurationException FieldError(string field)
        => new(ConfigErrorCodes.InvalidField, "probe", "C3003-B3", field);

    /// <summary>测试输出在 tests/…/bin/Debug/net8.0-windows，向上找解决方案文件定位仓库根。</summary>
    private static string? FindRepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 8 && dir is not null; i++, dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "OnlineTestSystem.slnx"))) return dir.FullName;
        }
        return null;
    }
}
