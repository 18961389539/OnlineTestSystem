using System.Runtime.InteropServices;

namespace OnlineTestSystem.Core.Services;

/// <summary>
/// 核心孔板流量 / ASTM 修正公式的原生实现入口（OnlineTestSystem.Native.dll）。
/// 源文件与构建脚本见仓库 native\OnlineTestSystem.Native。
/// </summary>
internal static class NativeAirPara
{
    private const string LibraryName = "OnlineTestSystem.Native";

    [DllImport(LibraryName, EntryPoint = "ots_flow_lps", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern double FlowLps(double holeSizeMm, double correctH, double orificePlateThicknessMm);

    [DllImport(LibraryName, EntryPoint = "ots_astm_k1", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern double AstmK1(double holeSizeMm, double testHInH2O, double btInHg);

    [DllImport(LibraryName, EntryPoint = "ots_astm_flow_lps", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern double AstmFlowLps(double holeSizeMm, double correctHInH2O, double k1);

    [DllImport(LibraryName, EntryPoint = "ots_astm_p2_w", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern double AstmP2W(double flowLps, double correctHInH2O);

    [DllImport(LibraryName, EntryPoint = "ots_recompute_eta", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern double RecomputeEta(double rawTestP2, double correctedInputPower);

    [DllImport(LibraryName, EntryPoint = "ots_native_version", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int NativeVersion();
}
