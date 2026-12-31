using OnlineTestSystem.Core.Interfaces;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;

namespace OnlineTestSystem.Tests;

/// <summary>
/// 启动零点校准服务：缩回四路堵孔气缸 → 等待大气基准稳定 → 仪表内清零 → 回读验证。
/// 重点验证「不安全时绝不下发清零指令」：设备离线、读数不稳、稳定但不在大气、气缸缩回失败等。
/// </summary>
public class StartupZeroCalibrationTests
{
    private static readonly IoChannelMapping Mapping = new()
    {
        OpenCylinder = 3,
        EtaCylinder = 4,
        EtaCylinder2 = 9,
        EtaCylinder3 = 10
    };

    private static readonly int[] CylinderChannels = { 3, 4, 9, 10 };

    private static StartupZeroCalibrationOptions FastOptions() => new()
    {
        SampleIntervalMs = 1,
        StableSampleCount = 3,
        StabilityRangeKpa = 0.05,
        MaxAtmosphereReadingKpa = 1.0,
        StabilizeTimeoutMs = 20,
        PostZeroSettleMs = 0,
        VerifySampleCount = 2,
        VerifyToleranceKpa = 0.05
    };

    private static StartupZeroCalibrationService CreateService()
        => new(FastOptions(), delay: static (_, _) => Task.CompletedTask);

    [Fact]
    public async Task RunAsync_RetractsAllFourCylindersFirst_ThenZerosAndVerifies()
    {
        var sharedLog = new List<string>();
        var io = new FakeIo(sharedLog) { OutputsOn = { 3, 4, 9, 10 } };
        // 通大气稳定读数（均值 0.0167）→ 清零后回读 0.0
        var pressure = new FakePressure(sharedLog, 0.02, 0.01, 0.02, 0.0, 0.0);
        var phases = new List<StartupZeroCalibrationPhase>();

        StartupZeroCalibrationResult result = await CreateService().RunAsync(
            io, pressure, Mapping, phases.Add, log: null);

        Assert.True(result.Succeeded);
        Assert.Equal(StartupZeroCalibrationOutcome.Success, result.Outcome);
        Assert.Equal(StartupZeroCalibrationFailureReason.None, result.FailureReason);
        Assert.Equal(0.0167, result.MeanBeforeKpa!.Value, 4);
        Assert.Equal(0.0, result.MeanAfterKpa!.Value, 3);

        // 四路按映射全部置 false（缩回 = 该孔通气），且发生在清零之前
        Assert.Equal(CylinderChannels.SelectMany(c => new[] { (c, false) }), io.SetCalls);
        int zeroIndex = sharedLog.IndexOf("zero");
        Assert.True(zeroIndex >= 0);
        Assert.All(
            CylinderChannels.Select(c => sharedLog.IndexOf($"set:Y{c}=False")),
            i => Assert.True(i >= 0 && i < zeroIndex));
        Assert.Equal(1, pressure.ZeroCalls);

        // 阶段顺序：缩回 → 等大气 → 清零 → 验证
        Assert.Equal(
            new[]
            {
                StartupZeroCalibrationPhase.RetractingCylinders,
                StartupZeroCalibrationPhase.WaitingAtmosphere,
                StartupZeroCalibrationPhase.Zeroing,
                StartupZeroCalibrationPhase.Verifying
            },
            phases);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task RunAsync_Skips_WhenDeviceNotConnected(bool ioConnected, bool pressureConnected)
    {
        var io = new FakeIo(new List<string>()) { IsConnected = ioConnected };
        var pressure = new FakePressure(new List<string>(), 0.0) { IsConnected = pressureConnected };

        StartupZeroCalibrationResult result = await CreateService().RunAsync(io, pressure, Mapping);

        Assert.Equal(StartupZeroCalibrationOutcome.Skipped, result.Outcome);
        Assert.Equal(StartupZeroCalibrationFailureReason.None, result.FailureReason);
        Assert.Empty(io.SetCalls);
        Assert.Equal(0, pressure.ZeroCalls);
    }

    [Fact]
    public async Task RunAsync_AbortsWithoutZeroCommand_WhenChamberIsNotAtAtmosphere()
    {
        // 四路缩回后读数仍稳定在 16.8 kPa（孔被产品堵住/产品仍在吸气）：绝不能把真空当零点清零
        var io = new FakeIo(new List<string>());
        var pressure = new FakePressure(new List<string>(), 16.8);

        StartupZeroCalibrationResult result = await CreateService().RunAsync(io, pressure, Mapping);

        Assert.Equal(StartupZeroCalibrationOutcome.Failed, result.Outcome);
        Assert.Equal(StartupZeroCalibrationFailureReason.ChamberNotAtAtmosphere, result.FailureReason);
        Assert.Null(result.FailedChannel);
        Assert.Equal(16.8, result.MeanBeforeKpa!.Value, 3);
        Assert.Contains("not at atmosphere", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, pressure.ZeroCalls);
    }

    [Fact]
    public async Task RunAsync_AbortsWithoutZeroCommand_WhenReadingIsUnstable()
    {
        var io = new FakeIo(new List<string>());
        var readings = new List<double?>();
        for (int i = 0; i < 30; i++) readings.Add(i % 2 == 0 ? 0.0 : 0.5);
        var pressure = new FakePressure(new List<string>(), readings.ToArray());

        StartupZeroCalibrationResult result = await CreateService().RunAsync(io, pressure, Mapping);

        Assert.Equal(StartupZeroCalibrationOutcome.Failed, result.Outcome);
        Assert.Equal(StartupZeroCalibrationFailureReason.ReadingNotStable, result.FailureReason);
        Assert.Contains("did not stabilize", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, pressure.ZeroCalls);
    }

    [Fact]
    public async Task RunAsync_ReportsFailure_WhenCylinderRetractFails()
    {
        var io = new FakeIo(new List<string>());
        io.RejectChannel = 4;
        var pressure = new FakePressure(new List<string>(), 0.0);

        StartupZeroCalibrationResult result = await CreateService().RunAsync(io, pressure, Mapping);

        Assert.Equal(StartupZeroCalibrationOutcome.Failed, result.Outcome);
        Assert.Equal(StartupZeroCalibrationFailureReason.CylinderRetractRejected, result.FailureReason);
        Assert.Equal(4, result.FailedChannel);
        Assert.Contains("Y4", result.Message);
        Assert.Equal(0, pressure.ZeroCalls);
    }

    [Fact]
    public async Task RunAsync_ReportsFailure_WhenCylinderStillExtendedOnReadBack()
    {
        // SetChannel 应答成功但回读通道仍为 true（继电器粘连/未释放）：中止，不清零
        var io = new FakeIo(new List<string>());
        io.OutputsOn.Add(9);
        io.StickyOutputs.Add(9);
        var pressure = new FakePressure(new List<string>(), 0.0);

        StartupZeroCalibrationResult result = await CreateService().RunAsync(io, pressure, Mapping);

        Assert.Equal(StartupZeroCalibrationOutcome.Failed, result.Outcome);
        Assert.Equal(StartupZeroCalibrationFailureReason.CylinderStillExtended, result.FailureReason);
        Assert.Equal(9, result.FailedChannel);
        Assert.Contains("Y9", result.Message);
        Assert.Contains("still extended", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, pressure.ZeroCalls);
    }

    [Fact]
    public async Task RunAsync_ReportsFailure_WhenPressureReadingFails()
    {
        var io = new FakeIo(new List<string>());
        var pressure = new FakePressure(new List<string>(), (double?)null);

        StartupZeroCalibrationResult result = await CreateService().RunAsync(io, pressure, Mapping);

        Assert.Equal(StartupZeroCalibrationOutcome.Failed, result.Outcome);
        Assert.Equal(StartupZeroCalibrationFailureReason.PressureReadFailed, result.FailureReason);
        Assert.Contains("Pressure reading failed", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, pressure.ZeroCalls);
    }

    [Fact]
    public async Task RunAsync_ReportsFailure_WhenInstrumentZeroCommandFails()
    {
        var io = new FakeIo(new List<string>());
        var pressure = new FakePressure(new List<string>(), 0.02, 0.01, 0.02, 0.0, 0.0)
        {
            ZeroResult = new PressureZeroResult(PressureZeroOutcome.DeviceError, "-200,\"Execution error\"")
        };

        StartupZeroCalibrationResult result = await CreateService().RunAsync(io, pressure, Mapping);

        Assert.Equal(StartupZeroCalibrationOutcome.Failed, result.Outcome);
        Assert.Equal(StartupZeroCalibrationFailureReason.ZeroCommandFailed, result.FailureReason);
        Assert.Contains("zero command failed", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, pressure.ZeroCalls);
        Assert.Equal(0.0167, result.MeanBeforeKpa!.Value, 4);
    }

    [Fact]
    public async Task RunAsync_ReportsFailure_WhenReadBackExceedsTolerance()
    {
        var io = new FakeIo(new List<string>());
        var pressure = new FakePressure(new List<string>(), 0.02, 0.01, 0.02, 0.3, 0.3);

        StartupZeroCalibrationResult result = await CreateService().RunAsync(io, pressure, Mapping);

        Assert.Equal(StartupZeroCalibrationOutcome.Failed, result.Outcome);
        Assert.Equal(StartupZeroCalibrationFailureReason.VerifyOutOfTolerance, result.FailureReason);
        Assert.Contains("Read-back", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, pressure.ZeroCalls);
        Assert.Equal(0.3, result.MeanAfterKpa!.Value, 3);
    }

    private sealed class FakeIo : IIOController
    {
        private readonly List<string> _log;
        public FakeIo(List<string> log) => _log = log;

        public bool IsConnected { get; set; } = true;
        public List<(int Channel, bool On)> SetCalls { get; } = new();
        public HashSet<int> OutputsOn { get; } = new();
        /// <summary>SetChannel 返回失败（写不进去）的通道。</summary>
        public int? RejectChannel { get; set; }
        /// <summary>SetChannel 应答成功但回读始终为 true 的通道（模拟触点粘连）。</summary>
        public HashSet<int> StickyOutputs { get; } = new();

        public Task ConnectAsync(string portName, CancellationToken ct = default) => Task.CompletedTask;
        public Task DisconnectAsync() => Task.CompletedTask;

        public Task<bool> SetChannelAsync(int channel, bool on, CancellationToken ct = default)
        {
            SetCalls.Add((channel, on));
            _log.Add($"set:Y{channel}={on}");
            if (RejectChannel == channel) return Task.FromResult(false);
            if (StickyOutputs.Contains(channel)) return Task.FromResult(true);
            if (on) OutputsOn.Add(channel); else OutputsOn.Remove(channel);
            return Task.FromResult(true);
        }

        public Task<bool> SetAllOffAsync(CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> SetAllAsync(bool on, CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> SetBitmaskAsync(int bitmask, CancellationToken ct = default) => Task.FromResult(true);

        public Task<bool[]?> ReadOutputsAsync(CancellationToken ct = default)
        {
            var outputs = new bool[IoChannelMapping.OutputChannelCount];
            foreach (int channel in OutputsOn.Concat(StickyOutputs))
            {
                if (channel is >= 1 and <= IoChannelMapping.OutputChannelCount)
                    outputs[channel - 1] = true;
            }
            return Task.FromResult<bool[]?>(outputs);
        }

        public Task<bool[]?> ReadInputsAsync(CancellationToken ct = default) => Task.FromResult<bool[]?>(null);
        public Task<bool> SetChannelModeAsync(int channel, IoChannelMode mode, CancellationToken ct = default) => Task.FromResult(true);
        public Task<IoChannelMode?> ReadChannelModeAsync(int channel, CancellationToken ct = default) => Task.FromResult<IoChannelMode?>(null);
        public Task<bool> SetCommTimeoutAsync(double seconds, CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> SetInputUploadAsync(int mode, CancellationToken ct = default) => Task.FromResult(true);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FakePressure : IPressureMeter
    {
        private readonly List<string> _log;
        private readonly Queue<double?> _script = new();
        private double? _last;

        public FakePressure(List<string> log, params double?[] script)
        {
            _log = log;
            foreach (double? value in script) _script.Enqueue(value);
        }

        public bool IsConnected { get; set; } = true;
        public int ZeroCalls { get; private set; }
        public PressureZeroResult ZeroResult { get; set; } = PressureZeroResult.Success("ok");

        public Task ConnectAsync(string portName, CancellationToken ct = default) => Task.CompletedTask;
        public Task DisconnectAsync() => Task.CompletedTask;

        public Task<double?> ReadPressureAsync(CancellationToken ct = default)
        {
            if (_script.Count > 0) _last = _script.Dequeue();
            return Task.FromResult(_last);
        }

        public Task<bool> SwitchUnitAsync(PressureUnit unit, CancellationToken ct = default) => Task.FromResult(true);

        public Task<PressureZeroResult> ZeroModuleAsync(CancellationToken ct = default)
        {
            ZeroCalls++;
            _log.Add("zero");
            return Task.FromResult(ZeroResult);
        }

        public Task<string?> ReadFirmwareVersionAsync(CancellationToken ct = default) => Task.FromResult<string?>("TEST");
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
