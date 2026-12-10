namespace OnlineTestSystem.Wpf.ViewModels;

/// <summary>
/// 「预演执行计划」里的一行：只列真正会跑的步骤，序号按执行先后重排。
/// 文本在本地化后再存进来，界面模板保持纯绑定。
/// </summary>
public sealed record StepPlanRow(
    int Order,
    string Label,
    string Channels,
    string Duration,
    string Hole,
    string Judges);
