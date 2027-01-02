using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Wpf.Services;
using Serilog;


namespace OnlineTestSystem.Wpf.ViewModels;

/// <summary>
/// ModelSettingsViewModel 的分步限值表部分（partial 拆分）。
/// </summary>
public partial class ModelSettingsViewModel
{
    private void BuildStepRows()
    {
        if (StepRows.Count > 0) return;
        foreach (var step in TestSteps.All)
        {
            var row = new ModelStepRow(step);
            row.PropertyChanged += OnStepRowChanged;
            StepRows.Add(row);
        }
        // 先给标签赋值再铺序号与预演计划：否则页面在 LoadAsync 之前渲染时，
        // 五行的徽标全是默认值 1，预演表里也是空名字。
        RefreshStepRowLabels();
        RefreshStepRowOrderFlags();
    }

    /// <summary>
    /// 行内任意字段变化都视为配方变更。这里把行值同步回旧的整机字段，
    /// 让周期估算、校验、配置包导出等仍按整机读的链路保持一致。
    /// </summary>
    private void OnStepRowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_isLoading) return;

        // 派生 / 纯显示属性不算配方内容变更：
        //   Label、SubLabel 由 Hole 与判定项推导；OrderNo、IsLastInFlow、CanMove* 由重排推导；
        //   IsRowEditable 跟着 IsEnabled 走；JudgeCount 跟着六个 Judges* 走。
        // 不排除的话，构造期刷一次标签就会把刚打开的配方标成「未保存」，
        // 每次重排还会白跑 10 次整机字段同步。
        if (e.PropertyName is nameof(ModelStepRow.Label)
            or nameof(ModelStepRow.SubLabel)
            or nameof(ModelStepRow.FlowJudgeTooltip)
            or nameof(ModelStepRow.OrderNo)
            or nameof(ModelStepRow.IsLastInFlow)
            or nameof(ModelStepRow.CanMoveUp)
            or nameof(ModelStepRow.CanMoveDown)
            or nameof(ModelStepRow.IsRowEditable)
            or nameof(ModelStepRow.HasChanges)
            or nameof(ModelStepRow.JudgeCount))
        {
            return;
        }

        SyncFlatFromRows();
        SetDirty(true);
        OnPropertyChanged(nameof(EstimatedTestDurationSeconds));
        OnPropertyChanged(nameof(EstimatedTestDurationText));
        OnPropertyChanged(nameof(StepScaleText));
        OnPropertyChanged(nameof(StepSummaryText));
        if (e.PropertyName is nameof(ModelStepRow.Hole)
            || (e.PropertyName?.StartsWith("Judges", StringComparison.Ordinal) ?? false))
        {
            RefreshStepRowLabels();
        }
        if (e.PropertyName == nameof(ModelStepRow.IsEnabled))
        {
            // 流程条要把停用的步骤画成灰色，启用状态一变就得重绘。
            OnPropertyChanged(nameof(FlowOrderText));
        }

        // 行级变更高亮：与基线比较，决定表格左侧是否亮条。
        RefreshRowChangeFlags();

        // 业务校验摘要随输入实时更新：不要等用户点保存才逐条报错。
        RefreshValidationIssues();

        // 时长、孔径、判定项、启用状态一变，预演计划立刻跟着变。
        RefreshPlan();
    }

    private void LoadStepRows(VacuumModelSetting m)
    {
        bool prevLoading = _isLoading;
        _isLoading = true;
        try
        {
            m.EnsureStepLimits();
            foreach (var row in StepRows)
            {                row.HasHole = row.Step != TestSteps.Vac;
                row.Load(
                    m.GetStepLimit(row.Step),
                    row.Step switch
                    {
                        TestSteps.Open => m.EnableOpenTest,
                        TestSteps.Eta1 => m.EnableEta1Test,
                        TestSteps.Eta2 => m.EnableEta2Test,
                        TestSteps.Eta3 => m.EnableEta3Test,
                        _ => m.EnableVacTest
                    },
                    row.Step switch
                    {
                        TestSteps.Open => m.QTime,
                        TestSteps.Eta1 => m.EtaTime,
                        TestSteps.Eta2 => m.EtaTime2,
                        TestSteps.Eta3 => m.EtaTime3,
                        _ => m.VacTime
                    },
                    row.Step switch
                    {
                        TestSteps.Open => m.OpenHosize,
                        TestSteps.Eta1 => m.PHosize,
                        TestSteps.Eta2 => m.PHosize2,
                        TestSteps.Eta3 => m.PHosize3,
                        _ => 0
                    });
            }
            ApplyStepOrder(m.EffectiveStepOrder);
            RefreshStepRowLabels();
        }
        finally
        {
            _isLoading = prevLoading;
        }
    }

    /// <summary>按配方里的顺序重排表格行，并刷新上移/下移按钮的可用状态。</summary>
    private void ApplyStepOrder(IReadOnlyList<string> order)
    {
        for (int target = 0; target < order.Count; target++)
        {
            var row = StepRows.FirstOrDefault(r => r.Step == order[target]);
            if (row == null) continue;
            int current = StepRows.IndexOf(row);
            if (current != target) StepRows.Move(current, target);
        }
        RefreshStepRowOrderFlags();
    }

    private void RefreshStepRowOrderFlags()
    {
        for (int i = 0; i < StepRows.Count; i++)
        {
            StepRows[i].OrderNo = i + 1;
            StepRows[i].IsLastInFlow = i == StepRows.Count - 1;
            StepRows[i].CanMoveUp = i > 0;
            StepRows[i].CanMoveDown = i < StepRows.Count - 1;
        }
        OnPropertyChanged(nameof(FlowOrderText));
        OnPropertyChanged(nameof(HasCustomStepOrder));
        RefreshPlan();

        // 矩阵的列顺序必须跟步骤顺序一致；重排后整表重建。
        BuildStepMatrix();
    }

    /// <summary>与默认顺序一致时存空串，老库/老配置包的语义保持不变。</summary>
    private string BuildStepOrder()
    {
        var current = StepRows.Select(r => r.Step).ToList();
        bool isDefault = current.Count == TestSteps.All.Length
                         && current.SequenceEqual(TestSteps.All, StringComparer.OrdinalIgnoreCase);
        return isDefault ? string.Empty : string.Join(',', current);
    }

    [RelayCommand]
    private void MoveStepUp(ModelStepRow? row)
    {
        if (row == null) return;
        int index = StepRows.IndexOf(row);
        if (index <= 0) return;
        StepRows.Move(index, index - 1);
        RefreshStepRowOrderFlags();
        SetDirty(true);
    }

    [RelayCommand]
    private void MoveStepDown(ModelStepRow? row)
    {
        if (row == null) return;
        int index = StepRows.IndexOf(row);
        if (index < 0 || index >= StepRows.Count - 1) return;
        StepRows.Move(index, index + 1);
        RefreshStepRowOrderFlags();
        SetDirty(true);
    }

    /// <summary>一键回到内置顺序（全开 → 效率1 → 效率2 → 效率3 → 全堵）。</summary>
    [RelayCommand]
    private void ResetStepOrder()
    {
        if (!HasCustomStepOrder) return;   // 本来就是默认顺序，不必置脏
        ApplyStepOrder(TestSteps.All);
        SetDirty(true);
    }

    /// <summary>
    /// 行 → 旧整机字段。整机字段自 v3 起只是兼容层：各取「有语义的那一步」的值，
    /// 例如 VacuumLo/Hi 取全闭，P2Lo/Hi 取效率 1，避免下游读到无关步骤的数字。
    /// </summary>
    private void SyncFlatFromRows()
    {
        if (_syncingFlatFromRows) return;
        _syncingFlatFromRows = true;
        try
        {
            SyncFlatFromRowsCore();
        }
        finally
        {
            _syncingFlatFromRows = false;
        }
    }

    /// <summary>
    /// 旧整机字段 → 分步行。界面表格是主编辑入口，但代码里仍有直接给整机字段赋值的调用方
    /// （单测、复制配方、外部脚本），不双向同步会出现「界面改了、落库没改」的双真源。
    /// </summary>
    private void PushFlatToRow(string propertyName)
    {
        switch (propertyName)
        {
            case nameof(EnableOpenTest): SetRow(TestSteps.Open, r => r.IsEnabled = EnableOpenTest); break;
            case nameof(QTime): SetRow(TestSteps.Open, r => r.Time = QTime); break;
            case nameof(OpenHosize): SetRow(TestSteps.Open, r => r.Hole = OpenHosize); break;
            case nameof(OpenPowerLo): SetRow(TestSteps.Open, r => r.PowerLo = OpenPowerLo); break;
            case nameof(OpenPowerHi): SetRow(TestSteps.Open, r => r.PowerHi = OpenPowerHi); break;
            case nameof(OpenCurLo): SetRow(TestSteps.Open, r => r.CurLo = OpenCurLo); break;
            case nameof(OpenCurHi): SetRow(TestSteps.Open, r => r.CurHi = OpenCurHi); break;
            case nameof(QLo): SetRow(TestSteps.Open, r => r.QLo = QLo); break;
            case nameof(QHi): SetRow(TestSteps.Open, r => r.QHi = QHi); break;

            case nameof(EnableEta1Test): SetRow(TestSteps.Eta1, r => r.IsEnabled = EnableEta1Test); break;
            case nameof(EtaTime): SetRow(TestSteps.Eta1, r => r.Time = EtaTime); break;
            case nameof(PHosize): SetRow(TestSteps.Eta1, r => r.Hole = PHosize); break;
            case nameof(P2Lo): SetRow(TestSteps.Eta1, r => r.P2Lo = P2Lo); break;
            case nameof(P2Hi): SetRow(TestSteps.Eta1, r => r.P2Hi = P2Hi); break;
            case nameof(EfficLo): SetRow(TestSteps.Eta1, r => r.EfficLo = EfficLo); break;
            case nameof(EfficHi): SetRow(TestSteps.Eta1, r => r.EfficHi = EfficHi); break;

            case nameof(EnableEta2Test): SetRow(TestSteps.Eta2, r => r.IsEnabled = EnableEta2Test); break;
            case nameof(EtaTime2): SetRow(TestSteps.Eta2, r => r.Time = EtaTime2); break;
            case nameof(PHosize2): SetRow(TestSteps.Eta2, r => r.Hole = PHosize2); break;

            case nameof(EnableEta3Test): SetRow(TestSteps.Eta3, r => r.IsEnabled = EnableEta3Test); break;
            case nameof(EtaTime3): SetRow(TestSteps.Eta3, r => r.Time = EtaTime3); break;
            case nameof(PHosize3): SetRow(TestSteps.Eta3, r => r.Hole = PHosize3); break;

            case nameof(EnableVacTest): SetRow(TestSteps.Vac, r => r.IsEnabled = EnableVacTest); break;
            case nameof(VacTime): SetRow(TestSteps.Vac, r => r.Time = VacTime); break;
            case nameof(VacuumLo): SetRow(TestSteps.Vac, r => r.VacLo = VacuumLo); break;
            case nameof(VacuumHi): SetRow(TestSteps.Vac, r => r.VacHi = VacuumHi); break;
        }
    }

    private void SetRow(string step, Action<ModelStepRow> apply)
    {
        var row = StepRows.FirstOrDefault(r => r.Step == step);
        if (row != null) apply(row);
    }

    private void SyncFlatFromRowsCore()
    {
        var open = StepRows.FirstOrDefault(r => r.Step == TestSteps.Open);
        var eta1 = StepRows.FirstOrDefault(r => r.Step == TestSteps.Eta1);
        var eta2 = StepRows.FirstOrDefault(r => r.Step == TestSteps.Eta2);
        var eta3 = StepRows.FirstOrDefault(r => r.Step == TestSteps.Eta3);
        var vac = StepRows.FirstOrDefault(r => r.Step == TestSteps.Vac);

        if (open != null)
        {
            EnableOpenTest = open.IsEnabled;
            QTime = open.Time;
            OpenHosize = open.Hole;
            OpenPowerLo = open.PowerLo;
            OpenPowerHi = open.PowerHi;
            OpenCurLo = open.CurLo;
            OpenCurHi = open.CurHi;
            QLo = open.QLo;
            QHi = open.QHi;
        }
        if (eta1 != null)
        {
            EnableEta1Test = eta1.IsEnabled;
            EtaTime = eta1.Time;
            PHosize = eta1.Hole;
            P2Lo = eta1.P2Lo;
            P2Hi = eta1.P2Hi;
            EfficLo = eta1.EfficLo;
            EfficHi = eta1.EfficHi;
        }
        if (eta2 != null)
        {
            EnableEta2Test = eta2.IsEnabled;
            EtaTime2 = eta2.Time;
            PHosize2 = eta2.Hole;
        }
        if (eta3 != null)
        {
            EnableEta3Test = eta3.IsEnabled;
            EtaTime3 = eta3.Time;
            PHosize3 = eta3.Hole;
        }
        if (vac != null)
        {
            EnableVacTest = vac.IsEnabled;
            VacTime = vac.Time;
            VacuumLo = vac.VacLo;
            VacuumHi = vac.VacHi;
        }
    }

    private void RefreshStepRowLabels()
    {
        foreach (var row in StepRows)
        {
            row.Label = row.Step switch
            {
                TestSteps.Open => Loc.T("ChkFullOpenTest", "Full Open Test"),
                TestSteps.Eta1 => Loc.T("ChkEffTest1", "Efficiency Test 1"),
                TestSteps.Eta2 => Loc.T("ChkEffTest2", "Efficiency Test 2"),
                TestSteps.Eta3 => Loc.T("ChkEffTest3", "Efficiency Test 3"),
                _ => Loc.T("ChkFullClosedVac", "Full Closed Test")
            };
            string judge = Loc.F("ModelStepJudgeCount", "Judges {0}", row.JudgeCount);
            row.SubLabel = row.HasHole && row.Hole > 0
                ? $"Ø{row.Hole:0.##} · {judge}"
                : judge;

            // 全闭风量默认恒为 0、不参与判定；勾选后仍可判，只是需要额外说明。
            row.FlowJudgeTooltip = row.Step == TestSteps.Vac
                ? Loc.T("TipJudgeFlowVac",
                    "Full-closed flow is normally 0 and not judged by default; tick to include it in OK/NG.")
                : Loc.T("TipJudgeToggle",
                    "Tick to judge this item; clear to measure only.");
        }
    }
}
