using System.Runtime.CompilerServices;
using OnlineTestSystem.Hardware;

namespace OnlineTestSystem.Tests;

/// <summary>
/// 测试程序集启动钩子：允许离线用例把 settings.UseMockHardware 当作测试替身开关。
/// 产品进程不会执行这里，因此模拟硬件只在单元测试中可用。
/// </summary>
internal static class TestBootstrap
{
    [ModuleInitializer]
    internal static void Init() => HardwareManager.EnableSimulatedDevicesForTests = true;
}
