using OnlineTestSystem.Core.Interfaces;
using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Core.Services;

/// <summary>
/// 测试引擎的 Sampling 部分（partial 拆分，主文件为 TestEngine.cs）。
/// </summary>
public sealed partial class TestEngine
{
    private ElectricReading ScaleDcElectric(ElectricReading raw)
    {
        // 程控直流电源直接按额定直流电压供电，读数即产品端电压，不再乘旧工位的串联系数
        if (_supply.UsesProgrammableDc(_model)) return raw;
        if (raw.Voltage > 0 && raw.Voltage < _model.DcVoltageThreshold)
        {
            return raw with
            {
                Voltage = raw.Voltage * _model.DcSeriesMultiplier,
                Power = raw.Power * _model.DcSeriesMultiplier
            };
        }
        return raw;
    }

    private async Task<EnvironmentReading> ReadEnvironmentSafeAsync(CancellationToken ct)
    {
        if (_settings.EnableTempHumiSensor && _tempHumi.IsConnected)
        {
            EnvironmentReading? reading = null;
            try
            {
                reading = await _tempHumi.ReadAsync(ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                LogMessage?.Invoke($"Environment sensor read failed; using configured defaults: {ex.Message}");
            }

            if (reading.HasValue)
            {
                if (reading.Value.Quality == EnvironmentDataQuality.Invalid)
                {
                    return new EnvironmentReading(
                        _settings.DefaultTempC,
                        _settings.DefaultHumidityRh,
                        _settings.DefaultPressureKpa,
                        "Default",
                        EnvironmentDataQuality.Default,
                        "Temperature,Humidity,Pressure");
                }

                bool validTemperature = double.IsFinite(reading.Value.Temperature)
                                        && reading.Value.Temperature is >= 5 and <= 35;
                bool validHumidity = double.IsFinite(reading.Value.Humidity)
                                     && reading.Value.Humidity is >= 10 and <= 80;
                bool validPressure = double.IsFinite(reading.Value.AtmosphericPressure)
                                     && reading.Value.AtmosphericPressure is > 95 and < 107;
                double t = validTemperature ? reading.Value.Temperature : _settings.DefaultTempC;
                double h = validHumidity ? reading.Value.Humidity : _settings.DefaultHumidityRh;
                double p = validPressure ? reading.Value.AtmosphericPressure : _settings.DefaultPressureKpa;
                var fallbackFields = new List<string>(3);
                if (!validTemperature) fallbackFields.Add("Temperature");
                if (!validHumidity) fallbackFields.Add("Humidity");
                if (!validPressure) fallbackFields.Add("Pressure");
                string source = string.IsNullOrWhiteSpace(reading.Value.Source) ? "Sensor" : reading.Value.Source;
                if (fallbackFields.Count == 3)
                    return new EnvironmentReading(
                        t, h, p, "Default", EnvironmentDataQuality.Default, string.Join(',', fallbackFields));
                if (fallbackFields.Count > 0)
                    return new EnvironmentReading(
                        t, h, p, "Mixed", EnvironmentDataQuality.Mixed, string.Join(',', fallbackFields));

                var quality = string.Equals(source, "Mock", StringComparison.OrdinalIgnoreCase)
                    ? EnvironmentDataQuality.Mock
                    : EnvironmentDataQuality.Measured;
                return new EnvironmentReading(t, h, p, source, quality);
            }
        }
        return new EnvironmentReading(
            _settings.DefaultTempC,
            _settings.DefaultHumidityRh,
            _settings.DefaultPressureKpa,
            "Default",
            EnvironmentDataQuality.Default,
            "Temperature,Humidity,Pressure");
    }

    /// <summary>
    /// 解析本次测试使用的标定档。
    /// 配方显式绑定（<see cref="VacuumModelSetting.CalibrationProfileKey"/> 非空）时以配方为准，
    /// 这样同一工位切换机型不会再因为实测电压落在 150V 两侧而自动换成另一套系数；
    /// 绑定为空时沿用历史行为——按实测电压自动选档（&gt;150V → Amend3a，≤150V → Amend3b）。
    /// </summary>
    private CalibrationProfile ResolveCalibrationProfile(double testVolt)
    {
        var key = _model.CalibrationProfileKey;
        if (!string.IsNullOrWhiteSpace(key))
        {
            if (string.Equals(_amend3a.ProfileKey, key, StringComparison.OrdinalIgnoreCase))
                return _amend3a;
            if (string.Equals(_amend3b.ProfileKey, key, StringComparison.OrdinalIgnoreCase))
                return _amend3b;

            throw new TestConfigurationException(
                ConfigErrorCodes.ProfileNotFound,
                $"Calibration profile '{key}' is missing for model '{_model.ModelName}'.",
                _model.ModelName, key);
        }
        return AirParaCalculator.SelectCalibrationProfile(testVolt, _amend3a, _amend3b);
    }

    private async Task<bool> WaitPhaseAsync(string label, int targetSeconds, DateTime startedAt, CancellationToken ct)
    {
        int waitSec = Math.Max(1, targetSeconds - 1);
        for (int i = 0; i < waitSec; i++)
        {
            // 程控供电模式：稳压阶段全程监控电压/频率容差与电源故障位，超差立即中止
            var supplyCheck = await _supply.CheckToleranceAsync(ct);
            if (!supplyCheck.Ok)
            {
                LogMessage?.Invoke($"[Supply] Supply error during voltage stabilization: {supplyCheck.ErrorKey}");
                _lastSampleFailure = SupplyFailureMessage(supplyCheck.ErrorKey);
                return false;
            }

            var elec = await _electric.ReadAsync(ct);

            // 稳压阶段的两种失败必须分开记：读不到电表是通讯问题，电流跌落才是产品下电。
            // 以前两者都直接返回 false，调用方统一报 "Power Off - Test Fail"，
            // 现场拿着「产品下电」去查产品，实际坏的是串口线或电表。
            if (!elec.HasValue)
            {
                LogMessage?.Invoke("[Wait] Electric meter read failed (no response or CRC mismatch)");
                _lastSampleFailure = L("ErrElectricRead", "Electric Read Error - Test Fail");
                return false;
            }

            var scaled = ScaleDcElectric(elec.Value);
            if (scaled.Current <= 0.05)
            {
                LogMessage?.Invoke("[Wait] Current dropped during voltage stabilization; treating as product power-off");
                _lastSampleFailure = L("ErrPowerOff", "Power Off - Test Fail");
                return false;
            }

            Publish(CurrentSnapshot with
            {
                Phase = TestPhase.WaitingStabilize,
                ElapsedSeconds = (int)(DateTime.UtcNow - startedAt).TotalSeconds,
                StepMessage = $"{label}：{i + 1}s",
                StepIndex = _stepIndex,
                TotalSteps = _totalSteps,
                StepProgress = (i + 1.0) / waitSec,
                StepRemainingSeconds = waitSec - i - 1,
                LiveElectric = scaled
            });
            await Task.Delay(1000, ct);
        }
        return true;
    }

    private async Task<(ElectricReading AvgElectric, List<double> Pressures)?> CollectSamplesAsync(
        int count,
        double shutHFactor,
        bool applyShutH,
        CancellationToken ct)
    {
        var volts = new List<double>();
        var curs = new List<double>();
        var pows = new List<double>();
        var freqs = new List<double>();
        var pressures = new List<double>();

        for (int i = 0; i < count; i++)
        {
            var supplyCheck = await _supply.CheckToleranceAsync(ct);
            if (!supplyCheck.Ok)
            {
                LogMessage?.Invoke($"[Supply] Supply error during sampling: {supplyCheck.ErrorKey}");
                _lastSampleFailure = SupplyFailureMessage(supplyCheck.ErrorKey);
                return null;
            }

            var elec = await _electric.ReadAsync(ct);
            var press = await _pressure.ReadPressureAsync(ct);

            // ⚠️ 读取失败必须显式中止，绝不能当 0 用：VB6 的 Read_CONST211 失败时静默返回 0
            // （modCONST218A.bas:55-89），0 会流入 IEC 计算导致流量/效率/真空度全错并被判 NG 写库。
            if (!elec.HasValue)
            {
                LogMessage?.Invoke("[Sample] Electric meter read failed (no response or CRC mismatch)");
                _lastSampleFailure = L("ErrElectricRead", "Electric Read Error - Test Fail");
                return null;
            }

            if (!press.HasValue)
            {
                LogMessage?.Invoke("[Sample] Vacuum meter read failed (no response or unparsable response)");
                _lastSampleFailure = L("ErrVacuumRead", "Vacuum Read Error - Test Fail");
                return null;
            }

            var scaled = ScaleDcElectric(elec.Value);
            if (scaled.Current <= 0.05)
            {
                LogMessage?.Invoke("[Sample] Current dropped during sampling; treating as product power-off");
                _lastSampleFailure = L("ErrPowerOff", "Power Off - Test Fail");
                return null;
            }

            volts.Add(scaled.Voltage);
            curs.Add(scaled.Current);
            pows.Add(scaled.Power);
            freqs.Add(scaled.Frequency);
            pressures.Add(press.Value * (applyShutH ? shutHFactor : 1.0));

            if (i < count - 1) await Task.Delay(200, ct);
        }

        var avg = new ElectricReading(
            AirParaCalculator.AggregateAverage(volts),
            AirParaCalculator.AggregateAverage(curs),
            AirParaCalculator.AggregateAverage(pows),
            AirParaCalculator.AggregateAverage(freqs));
        return (avg, pressures);
    }
}
