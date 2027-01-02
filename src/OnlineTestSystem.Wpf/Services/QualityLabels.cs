using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Wpf.Services;

/// <summary>
/// 质量页统一的本地化标签映射：测量项、预警类型/规则/状态。
/// 未知键回退到本地化的“其他”，不把内部枚举名、规则键或测量项键直接暴露给操作员。
/// </summary>
public static class QualityLabels
{
    public static string Item(string? key) => key switch
    {
        QualityStatisticsKeys.ItemFlow => Loc.T("QaItemFlow", "Air flow"),
        QualityStatisticsKeys.ItemPower => Loc.T("QaItemPower", "Input power"),
        QualityStatisticsKeys.ItemCurrent => Loc.T("QaItemCurrent", "Open current"),
        QualityStatisticsKeys.ItemP2 => Loc.T("QaItemP2", "Suction power"),
        QualityStatisticsKeys.ItemEfficiency => Loc.T("QaItemEfficiency", "Efficiency"),
        QualityStatisticsKeys.ItemVacuum => Loc.T("QaItemVacuum", "Full Closed Vacuum"),
        QualityStatisticsKeys.ItemOpenVacuum => Loc.T("QaItemOpenVacuum", "Open vacuum"),
        QualityStatisticsKeys.ItemOpenP2 => Loc.T("QaItemOpenP2", "Open suction power"),
        QualityStatisticsKeys.ItemOpenEta => Loc.T("QaItemOpenEta", "Open efficiency"),
        QualityStatisticsKeys.ItemAirWatts => Loc.T("QaItemAirWatts", "Air watts"),
        QualityStatisticsKeys.ItemVacPower => Loc.T("QaItemVacPower", "Closed input power"),
        QualityStatisticsKeys.ItemVacCurrent => Loc.T("QaItemVacCurrent", "Closed current"),
        QualityStatisticsKeys.ItemVacQ => Loc.T("QaItemVacQ", "Closed air flow"),
        QualityStatisticsKeys.ItemVacP2 => Loc.T("QaItemVacP2", "Closed suction power"),
        QualityStatisticsKeys.ItemVacEta => Loc.T("QaItemVacEta", "Closed efficiency"),
        QualityStatisticsKeys.UnknownReason => Loc.T("QaItemUnknown", "Unidentified"),
        _ => Loc.T("QaItemOther", "Other item")
    };

    public static string AlertKind(QualityAlertKind kind) => kind switch
    {
        QualityAlertKind.BeyondLimits => Loc.T("QaKindBeyondLimits", "Point beyond control limit"),
        QualityAlertKind.ContinuousShift => Loc.T("QaKindShift", "Continuous shift"),
        QualityAlertKind.VolatilitySpike => Loc.T("QaKindVolatility", "Volatility spike"),
        QualityAlertKind.NgSpike => Loc.T("QaKindNgSpike", "NG run"),
        _ => Loc.T("QaKindOther", "Other alert type")
    };

    public static string AlertRule(string? ruleKey) => ruleKey switch
    {
        QualityAlertRules.BeyondLimits => Loc.T("QaRuleBeyondLimits", "One point outside the ±3σ control limit"),
        QualityAlertRules.RunShift => Loc.T("QaRuleRunShift", "7 or more points on one side of the centre line"),
        QualityAlertRules.MovingRange => Loc.T("QaRuleMovingRange", "Moving range over its upper control limit"),
        QualityAlertRules.NgRun => Loc.T("QaRuleNgRun", "Consecutive NG units"),
        _ => Loc.T("QaRuleOther", "Other rule")
    };

    public static string AlertStatus(QualityAlertStatus status) => status switch
    {
        QualityAlertStatus.Acknowledged => Loc.T("QaStatusAck", "Acknowledged"),
        QualityAlertStatus.Resolved => Loc.T("QaStatusResolved", "Resolved"),
        _ => Loc.T("QaStatusOpen", "Open")
    };
}
