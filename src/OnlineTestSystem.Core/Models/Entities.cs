namespace OnlineTestSystem.Core.Models;

public class AppPassword
{
    public int Id { get; set; }
    public string PasswordValue { get; set; } = "123456";
    public DateTime UpdatedAt { get; set; } = DateTime.Now;
}

public class VacuumModelSetting
{
    public int Id { get; set; }
    public string ModelName { get; set; } = "C3003-B3";
    public int LineNum { get; set; } = 1;

    // ── 报表参数（机型级）──────────────────────────────────────────────
    // 仅写入测试记录并显示在报告上，不参与 OK/NG 判定。
    // 对应老程序 ConditionSet.ini [CONDITION] MODELNAME / SERIALNO / SAMPLENO
    // 与 APRecHead.MotorModel / ProductName / ProductModel。
    /// <summary>报表参数 · 电机型号。</summary>
    public string MotorModel { get; set; } = string.Empty;

    /// <summary>报表参数 · 产品名称。</summary>
    public string ProductName { get; set; } = string.Empty;

    /// <summary>报表参数 · 产品型号。</summary>
    public string ProductModel { get; set; } = string.Empty;

    public double OpenPowerHi { get; set; } = 800;
    public double OpenPowerLo { get; set; } = 0;
    public double QHi { get; set; } = 100;
    public double QLo { get; set; } = 0;
    public double EfficHi { get; set; } = 90;
    public double EfficLo { get; set; } = 10;
    public double P2Hi { get; set; } = 900;
    public double P2Lo { get; set; } = 0;
    public double VacuumHi { get; set; } = 50;
    public double VacuumLo { get; set; } = 0;
    public double P3Hi { get; set; } = 2000;
    public double P3Lo { get; set; } = 0;
    public double OpenCurHi { get; set; } = 10;
    public double OpenCurLo { get; set; } = 0;

    public double PHosize { get; set; } = 19;
    public double PHosize2 { get; set; } = 16;
    public double PHosize3 { get; set; } = 23;
    public double OpenHosize { get; set; } = 50;

    /// <summary>
    /// 孔板厚度 s（mm）：国标/欧标 B 法孔板风量系数 α = 0.595 + 0.0776·s/d − 0.0017·h 使用；
    /// 默认 2.0 mm（老程序固定值），美标 ASTM 分支不使用此参数。
    /// </summary>
    public double OrificePlateThicknessMm { get; set; } = 2.0;

    public int QTime { get; set; } = 5;
    public int EtaTime { get; set; } = 5;
    public int EtaTime2 { get; set; } = 10;
    public int EtaTime3 { get; set; } = 10;
    public int VacTime { get; set; } = 5;

    // ── 连续稳定采样 / 自适应稳定判断（v3.8）────────────────────────────
    // 默认关闭：标准规定固定测试时长的步骤保持原等待；只有显式启用并允许的步骤
    // 才在气缸动作后立即连续采样、稳定即停；始终不稳定则在到达上限时间后停止，
    // 两种停止方式都取最后 5 个采样点作为正式样本（不再额外采一轮）。
    /// <summary>是否启用连续稳定采样/自适应稳定判断（默认关闭，避免缩短标准规定的固定时长）。</summary>
    public bool AdaptiveStabilityEnabled { get; set; }

    /// <summary>允许使用自适应判断的步骤（逗号分隔，见 TestSteps）；空串表示启用时作用于全部启用步骤，None 表示全部不启用。</summary>
    public string AdaptiveStabilitySteps { get; set; } = string.Empty;

    /// <summary>连续稳定采样最小等待时间（ms）。</summary>
    public int AdaptiveMinWaitMs { get; set; } = 1000;

    /// <summary>连续稳定采样最大等待时间（ms）；实际停止上限取它与步骤设定时长（QTime 等）的较小值。</summary>
    public int AdaptiveMaxWaitMs { get; set; } = 10000;

    /// <summary>滑动窗口样本数。</summary>
    public int AdaptiveWindowSize { get; set; } = 10;

    /// <summary>连续稳定窗口数。</summary>
    public int AdaptiveStableWindows { get; set; } = 3;

    /// <summary>输入功率变异系数阈值（%）。</summary>
    public double AdaptivePowerFluctuationPct { get; set; } = 1.0;

    /// <summary>真空度峰峰值/标准差阈值（%）。</summary>
    public double AdaptiveVacuumFluctuationPct { get; set; } = 0.5;

    /// <summary>稳定判断采样间隔（ms），推荐 100～200ms。</summary>
    public int AdaptiveSamplingIntervalMs { get; set; } = 150;

    /// <summary>该步骤是否允许使用自适应稳定判断。</summary>
    public bool IsAdaptiveStabilityEnabledFor(string step)
    {
        if (!AdaptiveStabilityEnabled) return false;
        if (string.IsNullOrWhiteSpace(AdaptiveStabilitySteps)) return true;
        return TestSteps.ParseItems(AdaptiveStabilitySteps)
            .Contains(step, StringComparer.OrdinalIgnoreCase);
    }

    public double RotateVol { get; set; } = 220;

    /// <summary>风量单位：L/s、m³/min 或 CFM（美标）。</summary>
    public FlowUnit FlowUnit { get; set; } = FlowUnit.LiterPerSecond;

    public int NgTime { get; set; } = 2;

    // ── 适用标准与试验电源参数 ─────────────────────────────────────────
    /// <summary>适用标准/市场：决定默认电压/频率/单位与报表口径。</summary>
    public TestStandard Standard { get; set; } = TestStandard.CN;

    /// <summary>额定频率（Hz）：50 国标/欧标，60 美标。</summary>
    public double RatedFrequencyHz { get; set; } = 50;

    /// <summary>试验电压容差百分比（默认 ±1%）；程控电源闭环监控与判定使用。</summary>
    public double VoltageTolerancePct { get; set; } = 1.0;

    /// <summary>程控电源限流（A）；0 = 未显式设置，按生效供电类型取设备最大电流（交流 30 A / 直流 20 A）。</summary>
    public double CurrentLimitA { get; set; }

    // ── 电池产品 / 额定电压范围（v3.6）──────────────────────────────────
    /// <summary>是否电池供电产品：按直流/满电口径测试，PSU 替代电池时在快照与报告标注。</summary>
    public bool IsBatteryProduct { get; set; }

    /// <summary>额定电压范围下限（V）；0 表示未配置范围，按 RotateVol 单值试验。</summary>
    public double RatedVoltageMin { get; set; }

    /// <summary>额定电压范围上限（V）；0 表示未配置范围。</summary>
    public double RatedVoltageMax { get; set; }

    // ── 环境数据要求（v3.7）──────────────────────────────────────────────
    // 环境范围随配方保存：不同测试方法/客户标准对温湿度、气压的允许范围不同，
    // 不能再用一份全局硬编码范围把「实际环境超限」误判成「传感器故障」。

    /// <summary>生产模式下环境数据不满足要求时是否必须中止（或允许默认值继续并标记）。</summary>
    public EnvironmentRequirement EnvironmentRequirementMode { get; set; } = EnvironmentRequirement.AllowFallback;

    /// <summary>
    /// 仅测量模式（v3.8）：所有指标照常采集并记录，但不产生 OK/NG 判定。
    /// 该模式下终态固定为 NotTested（界面显示“仅测量”），任何入口都不得输出 OK。
    /// </summary>
    public bool MeasurementOnlyMode { get; set; }

    /// <summary>环境温度允许下限（°C）。</summary>
    public double EnvTempMinC { get; set; } = 21;
    /// <summary>环境温度允许上限（°C）。</summary>
    public double EnvTempMaxC { get; set; } = 25;
    /// <summary>环境湿度允许下限（%RH）。</summary>
    public double EnvHumidityMinRh { get; set; } = 45;
    /// <summary>环境湿度允许上限（%RH）。</summary>
    public double EnvHumidityMaxRh { get; set; } = 55;
    /// <summary>大气压力允许下限（kPa）。</summary>
    public double EnvPressureMinKpa { get; set; } = 86;
    /// <summary>大气压力允许上限（kPa）。</summary>
    public double EnvPressureMaxKpa { get; set; } = 106;

    /// <summary>配方环境范围；零值/非法值时回退到历史默认范围。</summary>
    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    [System.Text.Json.Serialization.JsonIgnore]
    public EnvironmentRange EnvironmentRange
        => new(EnvTempMinC, EnvTempMaxC, EnvHumidityMinRh, EnvHumidityMaxRh, EnvPressureMinKpa, EnvPressureMaxKpa);

    /// <summary>是否配置了有效的额定电压范围（上下限都大于 0 且下限不大于上限）。</summary>
    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    [System.Text.Json.Serialization.JsonIgnore]
    public bool HasRatedVoltageRange
        => double.IsFinite(RatedVoltageMin) && double.IsFinite(RatedVoltageMax)
           && RatedVoltageMin > 0 && RatedVoltageMax >= RatedVoltageMin;

    /// <summary>
    /// 试验电压：配置了额定电压范围时取范围中值（如 220–240 V → 230 V），
    /// 否则沿用单值 RotateVol。所有测试/供电/快照路径统一读这里，避免范围与单值漂移。
    /// </summary>
    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    [System.Text.Json.Serialization.JsonIgnore]
    public double EffectiveTestVoltage
        => HasRatedVoltageRange
            ? Math.Round((RatedVoltageMin + RatedVoltageMax) / 2.0, 4, MidpointRounding.AwayFromZero)
            : RotateVol;

    /// <summary>电池产品按直流供电口径处理；其余按配方配置的供电类型。</summary>
    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    [System.Text.Json.Serialization.JsonIgnore]
    public PowerSupplyType EffectivePowerSupplyType
        => SupplyTypeRules.EffectiveSupplyType(IsBatteryProduct, PowerSupplyType);

    /// <summary>配置了额定电压范围时，按范围中值回填试验电压（RotateVol）。</summary>
    public void SyncTestVoltageFromRange()
    {
        if (HasRatedVoltageRange) RotateVol = EffectiveTestVoltage;
    }

    /// <summary>
    /// 生效的限流值（A）：配方未填或非法时按生效供电类型取设备最大电流；
    /// 超过设备最大值时按设备最大值兜底（校验层会单独拒绝超限配方）。
    /// </summary>
    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    [System.Text.Json.Serialization.JsonIgnore]
    public double EffectiveCurrentLimitA
    {
        get
        {
            double max = SupplyTypeRules.DefaultCurrentLimitA(EffectivePowerSupplyType);
            if (!double.IsFinite(CurrentLimitA) || CurrentLimitA <= 0) return max;
            return Math.Min(CurrentLimitA, max);
        }
    }

    /// <summary>真空度展示/记录单位：国标/欧标 kPa，美标 inH₂O。</summary>
    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    public PressureUnit VacuumUnit => TestStandardCatalog.VacuumUnit(Standard);

    public string FlowUnitLabel => FlowUnitConverter.Label(FlowUnit);

    public string VacuumUnitLabel => TestStandardCatalog.VacuumUnitLabel(Standard);

    // ── 随配方保存的流程/测量语义 ────────────────────────────────────────
    // 这些参数原先存在 AppRuntimeSettings，整站共用；不同产品换型时必须一起切换，
    // 否则会出现漏测、真空口径差 3 倍、低压产品功率差一倍等静默错数据。

    public bool EnableOpenTest { get; set; } = true;
    public bool EnableEta1Test { get; set; }
    public bool EnableEta2Test { get; set; }
    public bool EnableEta3Test { get; set; }
    public bool EnableVacTest { get; set; } = true;

    /// <summary>
    /// 真空度聚合是否沿用老程序口径：每孔自动读 5 次，去掉一个最大值和一个最小值后求平均；
    /// false 保留「取最大值」的备选口径。
    /// </summary>
    public bool LegacyDivideMaxHBy3 { get; set; } = true;

    /// <summary>
    /// 多孔全曲线最大值是否直接取实测最大记录（老程序 UseMaxRecord）；false 按老程序最小二乘曲线拟合。
    /// </summary>
    public bool UseMaxRecord { get; set; }

    /// <summary>
    /// 产品供电类型（交流/直流）：交流走 PA63000 变频电源，直流走数控直流电源。
    /// </summary>
    public PowerSupplyType PowerSupplyType { get; set; } = PowerSupplyType.Ac;

    /// <summary>该机型是否启用条码；影响 SN 写入与重测判重。</summary>
    public bool UseBarcode { get; set; }

    // ── 启动/复位判据（随机型配置，不再写死在引擎里）──────────────────────
    /// <summary>断电复位电流阈值（A）：上一件产品电流低于该值并稳定后才允许下一台测试。</summary>
    public double PowerOffResetCurrentA { get; set; } = 0.05;

    /// <summary>启动/复位电流连续有效时间（ms），用于抑制短时电流尖峰与抖动。</summary>
    public int StartCurrentHoldMs { get; set; } = 250;

    /// <summary>条码校验正则表达式；空串表示仅要求非空。</summary>
    public string BarcodePattern { get; set; } = string.Empty;

    /// <summary>
    /// 启用 SN 子串比对：扫码得到的 SN 必须包含 <see cref="BarcodeMatchText"/> 才允许启动测试。
    /// 仅在 <see cref="UseBarcode"/> 启用时生效，与 <see cref="BarcodePattern"/> 同时满足。
    /// </summary>
    public bool BarcodeMatchEnabled { get; set; }

    /// <summary>SN 必须包含的连续字符串（不区分大小写）；空串表示未配置。</summary>
    public string BarcodeMatchText { get; set; } = string.Empty;

    // ── 随配方保存的标签设置 ─────────────────────────────────────────────
    // 打印机队列仍属于工位级配置，只有标签尺寸/自动打印跟产品走。

    public double LabelWidthMm { get; set; } = 60;
    public double LabelHeightMm { get; set; } = 40;
    public bool AutoPrintLabel { get; set; }

    /// <summary>
    /// 配方选择的测试箱型标定档（旧程序口径）：
    /// <see cref="TestBoxes.BoxBProfileKey"/> = IEC62885-2（B 箱），
    /// <see cref="TestBoxes.BoxAProfileKey"/> = ASTM F558（A 箱）。
    /// 历史列里可能残留 Amend3a/Amend3b/空串，读取时由 <see cref="TestBoxes.ResolveBox"/> 兼容映射。
    /// </summary>
    public string CalibrationProfileKey { get; set; } = string.Empty;

    // ── 分步限值（v3）─────────────────────────────────────────────────
    // 六组上下限自 v3 起随步骤独立：不同孔板下的吸入功率/效率量级差一个数量级，
    // 用一套全局值必然误判。上方那些全局字段降级为「新建配方时的初始值」，
    // 运行时判定一律读这里，避免又变成双真源。

    public List<ModelStepLimit> StepLimits { get; set; } = new();

    /// <summary>
    /// 测试步骤的执行顺序（逗号分隔，见 <see cref="TestSteps"/>）。
    ///
    /// 空串 = 默认顺序 全开 → 效率1 → 效率2 → 效率3 → 全闭，这也是 v3.3 之前写死的顺序，
    /// 所以老库、老配置包不需要回填。配置里漏掉的步骤按默认顺序补在后面，
    /// 未知标识直接忽略 —— 顺序表永远不会让某个步骤「消失」。
    /// </summary>
    public string StepOrder { get; set; } = string.Empty;

    /// <summary>归一化后的执行顺序：已配置的在前，未配置的按默认顺序补齐。</summary>
    public IReadOnlyList<string> EffectiveStepOrder
    {
        get
        {
            var configured = TestSteps.ParseItems(StepOrder)
                .Select(raw => TestSteps.All.FirstOrDefault(
                    step => string.Equals(step, raw, StringComparison.OrdinalIgnoreCase)))
                .Where(step => step != null)
                .Select(step => step!)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            foreach (var step in TestSteps.All)
            {
                if (!configured.Contains(step, StringComparer.OrdinalIgnoreCase))
                    configured.Add(step);
            }
            return configured;
        }
    }

    /// <summary>该步骤是否启用（顺序表只管先后，不管开关）。</summary>
    public bool IsStepEnabled(string step) => step switch
    {
        TestSteps.Open => EnableOpenTest,
        TestSteps.Eta1 => EnableEta1Test,
        TestSteps.Eta2 => EnableEta2Test,
        TestSteps.Eta3 => EnableEta3Test,
        _ => EnableVacTest
    };

    /// <summary>
    /// 取某步骤的限值。缺失时不写回集合，而是按旧共享值临时兜底 ——
    /// 只读路径（报告复算、历史回看）不应该产生副作用。
    /// </summary>
    public ModelStepLimit GetStepLimit(string step)
        => StepLimits.FirstOrDefault(x => string.Equals(x.Step, step, StringComparison.OrdinalIgnoreCase))
           ?? SeedStepLimit(this, step);

    /// <summary>补齐缺失的步骤限值；返回是否补过，供保存流程决定要不要落盘。</summary>
    public bool EnsureStepLimits()
    {
        bool changed = false;
        foreach (var step in TestSteps.All)
        {
            if (StepLimits.Any(x => string.Equals(x.Step, step, StringComparison.OrdinalIgnoreCase)))
                continue;
            StepLimits.Add(SeedStepLimit(this, step));
            changed = true;
        }
        return changed;
    }

    /// <summary>
    /// 把另一份配方的业务字段整体复制到本实例（不含 Id / AddTime）。
    /// 分步限值按步骤 upsert：缺失的档用旧共享值补齐，对方没带的档保留不动。
    ///
    /// 为什么要有这个方法：保存配方（<c>OnlineTestRepository.ApplyModelAsync</c>）与
    /// 导入配置包（<c>ConfigPackageService.CopyModel</c>）原本各抄了一遍 46 个标量字段 +
    /// 13 个分步限值字段。新增一个字段只要漏掉其中一处，就会出现
    /// 「界面保存生效、配置包导入丢失」的静默漂移——两边都编译通过、都有测试，很难发现。
    /// </summary>
    /// <param name="includeModelName">
    /// 导入配置包时要改机型名；保存现有配方时不要改（ModelName 是查找键，改了等于新建一台）。
    /// </param>
    public void CopyValuesFrom(VacuumModelSetting source, bool includeModelName = false)
    {
        ArgumentNullException.ThrowIfNull(source);

        if (includeModelName) ModelName = source.ModelName.Trim();

        LineNum = source.LineNum;
        MotorModel = source.MotorModel?.Trim() ?? string.Empty;
        ProductName = source.ProductName?.Trim() ?? string.Empty;
        ProductModel = source.ProductModel?.Trim() ?? string.Empty;
        OpenPowerHi = source.OpenPowerHi;
        OpenPowerLo = source.OpenPowerLo;
        QHi = source.QHi;
        QLo = source.QLo;
        EfficHi = source.EfficHi;
        EfficLo = source.EfficLo;
        P2Hi = source.P2Hi;
        P2Lo = source.P2Lo;
        VacuumHi = source.VacuumHi;
        VacuumLo = source.VacuumLo;
        P3Hi = source.P3Hi;
        P3Lo = source.P3Lo;
        OpenCurHi = source.OpenCurHi;
        OpenCurLo = source.OpenCurLo;
        PHosize = source.PHosize;
        PHosize2 = source.PHosize2;
        PHosize3 = source.PHosize3;
        OpenHosize = source.OpenHosize;
        OrificePlateThicknessMm = source.OrificePlateThicknessMm;
        QTime = source.QTime;
        EtaTime = source.EtaTime;
        EtaTime2 = source.EtaTime2;
        EtaTime3 = source.EtaTime3;
        VacTime = source.VacTime;

        // 自适应稳定判断参数
        AdaptiveStabilityEnabled = source.AdaptiveStabilityEnabled;
        AdaptiveStabilitySteps = source.AdaptiveStabilitySteps?.Trim() ?? string.Empty;
        AdaptiveMinWaitMs = source.AdaptiveMinWaitMs;
        AdaptiveMaxWaitMs = source.AdaptiveMaxWaitMs;
        AdaptiveWindowSize = source.AdaptiveWindowSize;
        AdaptiveStableWindows = source.AdaptiveStableWindows;
        AdaptivePowerFluctuationPct = source.AdaptivePowerFluctuationPct;
        AdaptiveVacuumFluctuationPct = source.AdaptiveVacuumFluctuationPct;
        AdaptiveSamplingIntervalMs = source.AdaptiveSamplingIntervalMs;
        RotateVol = source.RotateVol;
        FlowUnit = source.FlowUnit;
        NgTime = source.NgTime;

        // 适用标准与试验电源参数
        Standard = source.Standard;
        RatedFrequencyHz = source.RatedFrequencyHz;
        VoltageTolerancePct = source.VoltageTolerancePct;
        // 旧配置包没有限流字段（0）：按生效供电类型回填设备最大电流后再落库。
        CurrentLimitA = double.IsFinite(source.CurrentLimitA) && source.CurrentLimitA > 0
            ? source.CurrentLimitA
            : source.EffectiveCurrentLimitA;
        // 电池产品 / 额定电压范围
        IsBatteryProduct = source.IsBatteryProduct;
        RatedVoltageMin = source.RatedVoltageMin;
        RatedVoltageMax = source.RatedVoltageMax;

        // 环境数据要求（v3.7）
        EnvironmentRequirementMode = source.EnvironmentRequirementMode;
        MeasurementOnlyMode = source.MeasurementOnlyMode;
        EnvTempMinC = source.EnvTempMinC;
        EnvTempMaxC = source.EnvTempMaxC;
        EnvHumidityMinRh = source.EnvHumidityMinRh;
        EnvHumidityMaxRh = source.EnvHumidityMaxRh;
        EnvPressureMinKpa = source.EnvPressureMinKpa;
        EnvPressureMaxKpa = source.EnvPressureMaxKpa;
        // 配置了电压范围时按中值回填试验电压，避免配置包里范围与单值不一致
        SyncTestVoltageFromRange();

        // 随配方走的测试口径与标签规格
        EnableOpenTest = source.EnableOpenTest;
        EnableEta1Test = source.EnableEta1Test;
        EnableEta2Test = source.EnableEta2Test;
        EnableEta3Test = source.EnableEta3Test;
        EnableVacTest = source.EnableVacTest;
        LegacyDivideMaxHBy3 = source.LegacyDivideMaxHBy3;
        UseMaxRecord = source.UseMaxRecord;
        PowerSupplyType = source.PowerSupplyType;
        UseBarcode = source.UseBarcode;
        PowerOffResetCurrentA = source.PowerOffResetCurrentA;
        StartCurrentHoldMs = source.StartCurrentHoldMs;
        BarcodePattern = source.BarcodePattern?.Trim() ?? string.Empty;
        BarcodeMatchEnabled = source.BarcodeMatchEnabled;
        BarcodeMatchText = source.BarcodeMatchText?.Trim() ?? string.Empty;
        LabelWidthMm = source.LabelWidthMm;
        LabelHeightMm = source.LabelHeightMm;
        AutoPrintLabel = source.AutoPrintLabel;
        CalibrationProfileKey = source.CalibrationProfileKey?.Trim() ?? string.Empty;
        // 箱型随配方保存：历史空值/Amend 键在读取时兼容映射，新保存统一写 BoxA/BoxB。
        StepOrder = source.StepOrder?.Trim() ?? string.Empty;

        // 分步限值按步骤 upsert。先补齐缺失步骤（用旧共享值），再覆盖对方带来的步骤；
        // 直接 Clear 会删掉对方没写的档，现场就会丢配置。
        EnsureStepLimits();
        foreach (var incoming in source.StepLimits)
        {
            var target = StepLimits.FirstOrDefault(
                x => string.Equals(x.Step, incoming.Step, StringComparison.OrdinalIgnoreCase));
            if (target == null)
            {
                target = new ModelStepLimit { Step = incoming.Step };
                StepLimits.Add(target);
            }

            target.PowerLo = incoming.PowerLo;
            target.PowerHi = incoming.PowerHi;
            target.CurLo = incoming.CurLo;
            target.CurHi = incoming.CurHi;
            target.QLo = incoming.QLo;
            target.QHi = incoming.QHi;
            target.VacLo = incoming.VacLo;
            target.VacHi = incoming.VacHi;
            target.P2Lo = incoming.P2Lo;
            target.P2Hi = incoming.P2Hi;
            target.EfficLo = incoming.EfficLo;
            target.EfficHi = incoming.EfficHi;
            target.JudgedItems = incoming.JudgedItems ?? string.Empty;
        }
    }

    /// <summary>
    /// v2 → v3 兼容：用旧的全局共享值生成某步骤的初始限值。
    /// 老库、老配置包导入后所有步骤都拿到同一套值，行为与升级前一致，
    /// 现场再按实际孔板逐个调整。
    /// </summary>
    public static ModelStepLimit SeedStepLimit(VacuumModelSetting model, string step) => new()
    {
        ModelId = model.Id,
        Step = step,
        PowerLo = model.OpenPowerLo,
        PowerHi = model.OpenPowerHi,
        CurLo = model.OpenCurLo,
        CurHi = model.OpenCurHi,
        QLo = model.QLo,
        QHi = model.QHi,
        VacLo = model.VacuumLo,
        VacHi = model.VacuumHi,
        P2Lo = model.P2Lo,
        P2Hi = model.P2Hi,
        EfficLo = model.EfficLo,
        EfficHi = model.EfficHi
    };

    public DateTime AddTime { get; set; } = DateTime.Now;
}

public class TestRecord
{
    public string RecId { get; set; } = string.Empty;
    public string Sn { get; set; } = "NA";
    public string ModelName { get; set; } = "NA";
    public int LineNum { get; set; } = 1;

    // ── 报表参数（测试时从配方冻结，老程序 APRecHead 同名字段）────────────
    public string MotorModel { get; set; } = string.Empty;
    public string ProductName { get; set; } = string.Empty;
    public string ProductModel { get; set; } = string.Empty;

    public double TestOpenPower { get; set; }
    public double TestQ { get; set; }

    /// <summary>多孔全曲线最大吸入功率（老程序 APRecHead.MaxP2Cal）。</summary>
    public double MaxP2Cal { get; set; }
    /// <summary>多孔全曲线最大风量（老程序 APRecHead.MaxFlowCal，单位同记录风量单位）。</summary>
    public double MaxFlowCal { get; set; }
    /// <summary>参与最大值计算的多孔曲线点（JSON：HoleSize/TestQ/TestP2/TestEta）。</summary>
    public string CurvePointsJson { get; set; } = string.Empty;
    public double TestOpenCurrent { get; set; }
    public int Rpm { get; set; }
    public double TestVacuum { get; set; }

    public double TestP2 { get; set; }
    public double TestEta { get; set; }
    public double TestP22 { get; set; }
    public double TestEta2 { get; set; }
    public double TestP3 { get; set; }
    public double TestEta3 { get; set; }
    public double ExportP { get; set; }
    /// <summary>缺省效率字符串列（历史兼容）；新代码一律读 <see cref="ExportEfficiencyPct"/>。</summary>
    public string ExportEta { get; set; } = "0";
    /// <summary>
    /// 效率数值（%），随机型/区域无关存储。计算、判定、报告与导出均以本字段为准；
    /// 老记录该列为 null 时按 <see cref="Services.EfficiencyValue"/> 严格兼容解析。
    /// </summary>
    public double? ExportEfficiencyPct { get; set; }

    public string TestValue { get; set; } = "NG";
    /// <summary>
    /// 测量终态（v3.8）：NotTested / Passed / Failed / Invalid / Incomplete / EquipmentError。
    /// 老记录为空串，按 TestValue 兼容解释。仅 TestValue=OK 且终态为 Passed 才允许正式放行。
    /// </summary>
    public string TestVerdict { get; set; } = string.Empty;

    /// <summary>测量终态原因码（见 <see cref="TestVerdictReasonCodes"/>）。</summary>
    public string VerdictReasonCode { get; set; } = string.Empty;

    public DateTime AddTime { get; set; } = DateTime.Now;

    public double TestPow1 { get; set; }
    public double TestPow2 { get; set; }
    public double TestPow3 { get; set; }
    public double TestCur1 { get; set; }
    public double TestCur2 { get; set; }
    public double TestCur3 { get; set; }
    public double TestQ1 { get; set; }
    public double TestQ2 { get; set; }
    public double TestQ3 { get; set; }
    public double TestVacuum1 { get; set; }
    public double TestVacuum2 { get; set; }
    public double TestVacuum3 { get; set; }

    // ── 全开 / 全闭阶段的派生量 ─────────────────────────────────────────
    // 六项判定全部可配之后，全开也会判真空度与吸入功率/效率、全闭也会判功率/电流/风量，
    // 这些值随记录落库：报告可见，事后可复算。
    // 0 视为「该记录没有这一项」（当时未启用该项判定），报告据此跳过，不伪造 NG 行。
    public double TestOpenVac { get; set; }
    public double TestOpenP2 { get; set; }
    public double TestOpenEta { get; set; }
    public double TestVacPower { get; set; }
    public double TestVacCurrent { get; set; }
    public double TestVacQ { get; set; }
    public double TestVacP2 { get; set; }
    public double TestVacEta { get; set; }

    public string Unit { get; set; } = "L/s";

    /// <summary>适用标准代码（CN/EU/US）。</summary>
    public string Standard { get; set; } = "CN";

    /// <summary>美标空气瓦特最大值（ASTM F558-21：0.117354 × CFM × inH₂O）；0 表示未计算。</summary>
    public double ExportAirWatts { get; set; }

    // ── 报告与追溯所需的现场快照 ────────────────────────────────────────
    // IEC 计算依赖温湿度与大气压，以下三项随记录冻结。

    public double EnvTempC { get; set; }
    public double EnvHumiRh { get; set; }
    public double EnvPressureKpa { get; set; }

    /// <summary>测试当时的上下限 / 启用步骤 / 标定档快照（JSON）。</summary>
    public string SpecSnapshotJson { get; set; } = string.Empty;

    // ── 专业报告追溯字段 ────────────────────────────────────────────────
    // 操作员在测试开始时冻结（而不是打印报告时取当前登录人），
    // 否则换班后补打报告会把别人的名字写在原始记录上。
    public string OperatorUserName { get; set; } = string.Empty;
    public string OperatorDisplayName { get; set; } = string.Empty;

    /// <summary>首次生成专业报告时分配的报告编号；未生成过为空。</summary>
    public string ReportNo { get; set; } = string.Empty;

    public ReportTemplateKind ReportTemplateKind { get; set; } = ReportTemplateKind.SingleUnitInspection;
    public string ReportTemplateVersion { get; set; } = string.Empty;

    /// <summary>总判定 NG 时的首要原因码（见 <see cref="ReportReasonCodes"/>）。</summary>
    public string ReasonCode { get; set; } = string.Empty;

    /// <summary>步骤采样点（JSON），用于报告原始曲线与事后追溯。</summary>
    public string SamplePointsJson { get; set; } = string.Empty;

    // ── 查询派生列（由 TestRecordItemIndex.ApplyTo 在保存/回填时写入）──────
    // 历史查询与质量下钻按规格版本、测量项筛选时直接命中这些列，
    // 不再把候选记录全量拉进内存逐条解析 SpecSnapshotJson / SamplePointsJson。
    /// <summary>规格版本键（QualityStatisticsService.SnapshotKey）；无快照为 null。</summary>
    public string? SpecVersionKey { get; set; }
    /// <summary>该记录包含的测量项位掩码；null 表示老记录尚未回填。</summary>
    public int? MeasuredItemMask { get; set; }
    /// <summary>判定为 NG 的测量项位掩码。</summary>
    public int? NgItemMask { get; set; }

    public DateTime? TestStartedAt { get; set; }
    public DateTime? TestEndedAt { get; set; }
}

public class CalibrationProfile
{
    /// <summary>
    /// 历史统一标定档键（平行迁移期间产生），仅用于旧数据迁移/历史报告追溯。
    /// 当前程序按箱型维护两套标定：BoxB（IEC62885-2 B 箱）与 BoxA（ASTM F558 A 箱）。
    /// </summary>
    public const string DefaultProfileKey = "Default";
    public const string BoxBProfileKey = TestBoxes.BoxBProfileKey;
    public const string BoxAProfileKey = TestBoxes.BoxAProfileKey;

    public int Id { get; set; }
    /// <summary>
    /// 标定档键：当前程序使用 BoxB / BoxA（按箱型）；Default/Amend3a/Amend3b 为历史兼容键。
    /// </summary>
    public string ProfileKey { get; set; } = DefaultProfileKey;
    public double KP2 { get; set; } = 1.0;
    public double KEta { get; set; } = 1.0;
    public double KOpenQ { get; set; } = 1.0;
    public double KOpenCur { get; set; } = 1.0;
    public double KOpenPow { get; set; } = 1.0;
    public double KShutH { get; set; } = 1.0;
    public double KRpm { get; set; } = 1.0;
    /// <summary>标定档记录的参考电压（报告/审计留痕用）；实时电压修正的 Vrv 取配方额定电压，不读此字段。</summary>
    public double StandardVoltage { get; set; } = 220;

    /// <summary>
    /// 按孔板直径(mm)配置的真空度修正系数表（JSON 数组：HoleSizeMm/Factor）。
    /// 空串 = 未配置：全闭孔沿用 <see cref="KShutH"/>，其他孔径按 1.0。
    /// 语义见 <c>CalibrationHoleFactors</c>。
    /// </summary>
    public string HoleFactorsJson { get; set; } = string.Empty;

    // ── 标定证书与标准器信息（专业标定报告需要）──────────────────────
    public string CertificateNo { get; set; } = string.Empty;
    public DateTime? CalibratedAt { get; set; }
    public DateTime? ValidUntil { get; set; }
    public string Laboratory { get; set; } = string.Empty;
    public string StandardDeviceModel { get; set; } = string.Empty;
    public string StandardDeviceSerialNumber { get; set; } = string.Empty;
    public double? UncertaintyPct { get; set; }
}

public class ShiftStatistics
{
    public int Id { get; set; }
    public string SerialNumber { get; set; } = "0";
    public int TotalNum { get; set; }
    public int OkNum { get; set; }
    public int NgNum { get; set; }
    public double OkPercent { get; set; }
    public bool UseSn { get; set; }
    public DateTime UpdatedAt { get; set; } = DateTime.Now;
}

public class AppRuntimeSettings
{
    public int Id { get; set; }
    public string ActiveModelName { get; set; } = "C3003-B3";

    public string Com4I4D { get; set; } = "COM1";
    public string Com218A { get; set; } = "COM3";
    public string ComZWD415 { get; set; } = "COM2";
    public string ComDwsp { get; set; } = "COM4";
    public string ComPowerSupply { get; set; } = "COM5";
    public string ComAcPowerSource { get; set; } = "COM6";

    public PowerSupplyProtocol PowerSupplyProtocol { get; set; } = PowerSupplyProtocol.ModbusRtu;

    /// <summary>
    /// 待机产品接入检测自动开测：待机时按配方有效供电类型闭合对应供电继电器并保持程控电源输出开启，
    /// 检测到产品接入电流（连续达到复位阈值与稳定时间）后自动启动完整测试流程。默认关闭。
    /// </summary>
    public bool EnableStandbyProductDetection { get; set; }

    /// <summary>
    /// 是否启用转速采集（老程序 ConditionSet.ini [RPM] VALUE：0 关闭、非 0 启用）。
    /// 启用后后台按老程序约 2s 周期读 SDD4040 脉冲计数，采样时记录最后一拍转速。
    /// </summary>
    public bool EnableRpmSensor { get; set; }
    /// <summary>转速采集串口（老程序 ComPara.ini [COMPORT] SDD4040）。</summary>
    public string ComRpm { get; set; } = string.Empty;

    // ── 全局电压设置（沿用旧版 AirPerformanceTestSystem 的处理口径）──────────
    // 旧版所有机型共用 ConditionSet.ini 的 RATEVOLTAGE / VolDiffer，
    // 直流电源另有 PowerSet.cfg 的 DCVCompensation / DCVDecimalPlaces。

    /// <summary>全局试验电压（V），所有机型共用；对应旧版 ConditionSet.ini 的 RATEVOLTAGE。</summary>
    public double TestVoltage { get; set; } = 220.0;

    /// <summary>启动电压差阈值（V）；实测与试验电压相差达到该值即弹窗确认，对应旧版 VolDiffer。</summary>
    public double VoltageDifferenceLimitV { get; set; } = 5.0;

    /// <summary>直流电源设定电压静态补偿（V）；实际设定值 = 试验电压 + 补偿，对应旧版 DCVCompensation。</summary>
    public double DcVoltageCompensation { get; set; } = 0.0;

    /// <summary>直流电源设定电压小数位数，对应旧版 DCVDecimalPlaces。</summary>
    public int DcVoltageDecimalPlaces { get; set; } = 3;

    /// <summary>IO 卡通道映射 JSON（功能 → Y/X 通道号）；空串表示默认映射，见 <see cref="IoChannelMapping"/>。</summary>
    public string IoChannelMapJson { get; set; } = string.Empty;

    /// <summary>
    /// 是否使用 Mock 仿真硬件。默认 false —— 若默认开启，产线部署忘记关闭就会「测」出假数据。
    /// 需要台架演示时在参数设置页手动勾选。
    /// </summary>
    /// <summary>历史“模拟硬件”开关。能力已移除，字段仅为兼容旧库与旧配置包保留，保存时恒写 false。</summary>
    public bool UseMockHardware { get; set; } = false;
    public double DefaultTempC { get; set; } = 20.0;
    public double DefaultHumidityRh { get; set; } = 60.0;
    public double DefaultPressureKpa { get; set; } = 101.3;

    /// <summary>
    /// 环境数据处理策略（v3.7）：仅生产模式，按配方环境要求决定。
    /// 字段保留用于兼容旧库列与配置包；写入时始终归一化为生产模式。
    /// </summary>
    public EnvironmentPolicy EnvironmentProcessingPolicy { get; set; } = EnvironmentPolicy.Production;

    public string Language { get; set; } = "zh-CN";

    // ── 报告与标签 ──────────────────────────────────────────────────────

    /// <summary>标签打印机名称（Windows 队列名）。空串表示打印时再选择。</summary>
    public string LabelPrinterName { get; set; } = string.Empty;

    // ── 设备运维 ────────────────────────────────────────────────────────

    /// <summary>串口掉线后是否自动重连（测试进行中不会重连，避免打断采样）。</summary>
    public bool AutoReconnect { get; set; } = true;

    /// <summary>启动时若距上次备份超过 24 小时，自动备份一次数据库。</summary>
    public bool AutoBackup { get; set; } = true;

    /// <summary>备份保留份数，超出后删除最旧的。</summary>
    public int BackupRetention { get; set; } = 14;

    /// <summary>自动备份间隔小时数，默认 24 小时。</summary>
    public int BackupIntervalHours { get; set; } = 24;

    /// <summary>备份目录；空表示使用数据根目录下的 Backups 子目录。相对路径也按数据根目录解析。</summary>
    public string BackupDirectory { get; set; } = string.Empty;

    // ── 账号与审计 ──────────────────────────────────────────────────────

    /// <summary>无操作多少分钟后锁定会话，敏感操作需重新登录。0 表示不锁定。</summary>
    public int SessionTimeoutMinutes { get; set; } = 15;

    /// <summary>审计记录保留天数；0 表示永久保留。清理前会更新锚定基线。</summary>
    public int AuditRetentionDays { get; set; }
}
