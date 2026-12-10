using System.Reflection;
using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Tests;

/// <summary>
/// 配方字段复制的完整性守卫。
///
/// 这段逻辑以前在「保存配方」和「导入配置包」里各抄了一份 46+13 个字段，
/// 新增字段时漏掉一处就会变成「界面保存生效、配置包导入丢失」，而且两边都能编译、都有测试。
/// 现在统一到 <see cref="VacuumModelSetting.CopyValuesFrom"/>，这个测试用反射遍历全部标量属性，
/// 以后任何人加了字段却没写进复制方法，测试会立刻失败。
/// </summary>
public class VacuumModelCopyTests
{
    [Fact]
    public void CopyValuesFrom_CopiesEveryScalarField()
    {
        var source = BuildFullyPopulatedModel();
        var target = new VacuumModelSetting();

        target.CopyValuesFrom(source);

        foreach (var property in ScalarProperties(includeModelName: false))
        {
            Assert.Equal(property.GetValue(source), property.GetValue(target));
        }
    }

    [Fact]
    public void CopyValuesFrom_CopiesModelNameOnlyWhenRequested()
    {
        var source = BuildFullyPopulatedModel();

        var kept = new VacuumModelSetting { ModelName = "Existing" };
        kept.CopyValuesFrom(source);
        Assert.Equal("Existing", kept.ModelName);

        var renamed = new VacuumModelSetting();
        renamed.CopyValuesFrom(source, includeModelName: true);
        Assert.Equal("probe", renamed.ModelName);
    }

    [Fact]
    public void CopyValuesFrom_UpsertsStepLimitsWithoutDroppingTargetSteps()
    {
        var source = BuildFullyPopulatedModel();
        source.StepLimits.Clear();
        // 只带一个步骤，且数值与原配方不同
        source.StepLimits.Add(new ModelStepLimit
        {
            Step = TestSteps.Eta1,
            PowerLo = 11, PowerHi = 22,
            CurLo = 0.1, CurHi = 0.2,
            QLo = 1, QHi = 2,
            VacLo = 3, VacHi = 4,
            P2Lo = 5, P2Hi = 6,
            EfficLo = 7, EfficHi = 8,
            JudgedItems = "InletPower"
        });

        // 目标已有全部 5 档；导入/保存不该把没带的 4 档删掉
        var target = new VacuumModelSetting { ModelName = "Existing" };
        target.EnsureStepLimits();
        Assert.Equal(TestSteps.All.Length, target.StepLimits.Count);

        target.CopyValuesFrom(source);

        Assert.Equal(TestSteps.All.Length, target.StepLimits.Count);
        var eta1 = target.GetStepLimit(TestSteps.Eta1);
        Assert.Equal(11, eta1.PowerLo);
        Assert.Equal(8, eta1.EfficHi);
        Assert.Equal("InletPower", eta1.JudgedItems);
    }

    // ── 反射构造「每个字段都非默认值」的实例 ──────────────────────────────

    private static VacuumModelSetting BuildFullyPopulatedModel()
    {
        var model = new VacuumModelSetting();
        foreach (var property in ScalarProperties(includeModelName: true))
            property.SetValue(model, SampleValue(property.PropertyType));
        return model;
    }

    /// <summary>
    /// 全部可读写的标量属性。排除主键、创建时间、机型名（查找键）与分步限值集合
    /// （集合走 upsert，另有专门用例）。
    /// </summary>
    private static IEnumerable<PropertyInfo> ScalarProperties(bool includeModelName)
        => typeof(VacuumModelSetting)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.CanRead && p.CanWrite)
            .Where(p => p.Name != nameof(VacuumModelSetting.Id)
                        && p.Name != nameof(VacuumModelSetting.AddTime))
            .Where(p => includeModelName || p.Name != nameof(VacuumModelSetting.ModelName))
            .Where(p => IsScalar(p.PropertyType));

    private static bool IsScalar(Type type)
        => type == typeof(string)
           || type == typeof(int)
           || type == typeof(double)
           || type == typeof(bool)
           || type == typeof(float)
           || type == typeof(decimal);

    private static object SampleValue(Type type)
    {
        if (type == typeof(string)) return "probe";
        if (type == typeof(bool)) return true;
        if (type == typeof(int)) return 7;
        if (type == typeof(float)) return 1.5f;
        if (type == typeof(decimal)) return 2.5m;
        return 123.456;
    }
}
