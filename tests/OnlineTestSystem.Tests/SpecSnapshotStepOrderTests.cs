using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Tests;

/// <summary>
/// 步骤顺序的快照语义（v3.4 引入，v3.5 补比较键）。
///
/// 两条不变量：
///   1. 快照只冻结「启用步骤」的顺序 —— 没跑的步骤位置无意义，写进去会让「挪动停用步骤」
///      也改掉快照，把同一流程的数据拆成两个规格版本；
///   2. 老记录没有 StepOrder 字段，但当时跑的就是默认顺序 —— 比较必须走 StepOrderKey
///      的投影，否则升级那一刻历史 Cpk 会被硬生生截成两段。
/// </summary>
public class SpecSnapshotStepOrderTests
{
    private static VacuumModelSetting Model(string? stepOrder = null)
    {
        var model = new VacuumModelSetting
        {
            ModelName = "SNAP-MODEL",
            EnableOpenTest = true,
            EnableEta1Test = false,
            EnableEta2Test = false,
            EnableEta3Test = false,
            EnableVacTest = true,
            StepOrder = stepOrder ?? string.Empty
        };
        model.EnsureStepLimits();
        return model;
    }

    [Fact]
    public void From_FreezesOnlyEnabledStepsInExecutionOrder()
    {
        var snap = SpecSnapshot.From(Model("Vac,Open"), new CalibrationProfile { ProfileKey = "Amend3a" });

        // 效率档未启用，不应出现在顺序里
        Assert.Equal($"{TestSteps.Vac},{TestSteps.Open}", snap.StepOrder);
    }

    [Fact]
    public void From_FollowsConfiguredOrderAcrossEnabledSteps()
    {
        var model = Model();
        model.EnableEta1Test = true;

        var snap = SpecSnapshot.From(model, new CalibrationProfile { ProfileKey = "Amend3a" });
        Assert.Equal($"{TestSteps.Open},{TestSteps.Eta1},{TestSteps.Vac}", snap.StepOrder);

        // 把全堵挪到最前，快照跟着变
        model.StepOrder = $"{TestSteps.Vac},{TestSteps.Open},{TestSteps.Eta1}";
        var reordered = SpecSnapshot.From(model, new CalibrationProfile { ProfileKey = "Amend3a" });
        Assert.Equal($"{TestSteps.Vac},{TestSteps.Open},{TestSteps.Eta1}", reordered.StepOrder);
    }

    [Fact]
    public void StepOrderKey_ProjectsLegacyRecordToDefaultOrder()
    {
        // v3.4 之前的记录：只有启用步骤，没有顺序字段
        var legacy = new SpecSnapshot { Steps = $"{TestSteps.Open},{TestSteps.Vac}" };
        Assert.Null(legacy.StepOrder);

        // 升级后同样的配方：显式写入了默认顺序
        var current = new SpecSnapshot
        {
            Steps = $"{TestSteps.Open},{TestSteps.Vac}",
            StepOrder = $"{TestSteps.Open},{TestSteps.Vac}"
        };

        // 两者是同一个流程，键必须相等，否则升级瞬间历史数据会被拆成两个规格版本
        Assert.Equal(legacy.StepOrderKey, current.StepOrderKey);
    }

    [Fact]
    public void StepOrderKey_DistinguishesActualReorder()
    {
        var forward = new SpecSnapshot
        {
            Steps = $"{TestSteps.Open},{TestSteps.Vac}",
            StepOrder = $"{TestSteps.Open},{TestSteps.Vac}"
        };
        var reversed = new SpecSnapshot
        {
            Steps = $"{TestSteps.Open},{TestSteps.Vac}",
            StepOrder = $"{TestSteps.Vac},{TestSteps.Open}"
        };

        Assert.NotEqual(forward.StepOrderKey, reversed.StepOrderKey);
    }

    [Fact]
    public void StepOrderKey_IgnoresDisabledStepsWhenLegacyRecordHasExtraSteps()
    {
        // 极端情况：老记录的 Steps 里混进一个现在已停用的步骤名（历史脏数据），
        // 投影时只认 TestSteps.All 里的规范步骤，不会抛也不会把键搞成乱序。
        var legacy = new SpecSnapshot { Steps = $"{TestSteps.Open},Unknown,{TestSteps.Vac}" };
        Assert.Equal($"{TestSteps.Open},{TestSteps.Vac}", legacy.StepOrderKey);
    }
}
