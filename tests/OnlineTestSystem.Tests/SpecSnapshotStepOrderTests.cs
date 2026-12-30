using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Tests;

/// <summary>
/// 步骤顺序的快照语义：快照只冻结「启用步骤」的顺序 —— 没跑的步骤位置无意义，
/// 写进去会让「挪动停用步骤」也改掉快照，把同一流程的数据拆成两个规格版本。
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

}
