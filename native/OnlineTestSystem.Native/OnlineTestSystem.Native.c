/*
 * OnlineTestSystem.Native
 * 核心空气动力学/孔板流量计算的本地实现（x64 Windows DLL，无 CRT 依赖）。
 *
 * 构建：见同目录 build.ps1（clang + lld-link，x86_64-pc-windows-msvc 目标，/nodefaultlib）。
 * 托管侧通过 OnlineTestSystem.Core.Services.NativeAirPara 以 Cdecl 调用。
 *
 * 公式口径必须与 AirParaCalculator 原托管实现逐项一致（IEC/GB 孔板 B 法与 ASTM F558-21 表 1）。
 */

/* MSVC 浮点运行时标记：无 CRT 链接时需要提供该符号。 */
int _fltused = 1;

#define OTS_EXPORT __declspec(dllexport)

static int ots_finite(double value) {
    return (value - value) == 0.0;
}

static double ots_abs(double value) {
    return value < 0.0 ? -value : value;
}

/* 与 .NET Math.Sqrt 相同的 IEEE 双精度平方根（x64 硬件 sqrtsd）。 */
static double ots_sqrt(double value) {
    return __builtin_sqrt(value);
}

/*
 * B 法孔板风量（L/s）：
 * alfa = 0.595 + 0.0776*s/d - 0.0017*h
 * q = alfa * 0.032 * d^2 * sqrt(h)
 * 参数：holeSizeMm=d(mm)，correctH=h(kPa)，orificePlateThicknessMm=s(mm)。
 */
OTS_EXPORT double ots_flow_lps(double holeSizeMm, double correctH, double orificePlateThicknessMm) {
    if (!(holeSizeMm > 0.1) || !ots_finite(correctH) || correctH < 0.0
        || !ots_finite(orificePlateThicknessMm) || orificePlateThicknessMm <= 0.0) {
        return 0.0;
    }

    double alfa = 0.595 + 0.0776 * orificePlateThicknessMm / holeSizeMm - 0.0017 * correctH;
    return alfa * 0.032 * holeSizeMm * holeSizeMm * ots_sqrt(correctH);
}

typedef struct OtsAstmK1Entry {
    double holeInch;
    double a;
    double b;
    double c;
} OtsAstmK1Entry;

/* ASTM F558-21 表 1：15 个标准孔径（2.500 in ~ 0.250 in）。 */
static const OtsAstmK1Entry OTS_ASTM_K1_TABLE[15] = {
    { 2.5,   0.5660, 0.59024, 1.0400 },
    { 2.25,  0.5709, 0.5878,  1.0279 },
    { 2.0,   0.5757, 0.5853,  1.0157 },
    { 1.75,  0.5695, 0.5839,  1.0235 },
    { 1.5,   0.5719, 0.5820,  1.0165 },
    { 1.375, 0.5680, 0.5826,  1.0235 },
    { 1.25,  0.5717, 0.5814,  1.0152 },
    { 1.125, 0.5675, 0.5819,  1.0225 },
    { 1.0,   0.5687, 0.5785,  1.0146 },
    { 0.875, 0.5740, 0.5841,  1.0158 },
    { 0.75,  0.5715, 0.5807,  1.0138 },
    { 0.625, 0.5692, 0.5767,  1.0104 },
    { 0.5,   0.5694, 0.5786,  1.0138 },
    { 0.375, 0.5553, 0.5754,  1.0263 },
    { 0.25,  0.5575, 0.5955,  1.0468 }
};

/*
 * ASTM F558-21 表 1 孔板流量系数 K1：
 * K1 = (A*r^2 - B) / (r^2 - C)
 * r = (0.4912*Bt - 0.03607*h) / (0.4912*Bt)
 * 参数：holeSizeMm(mm)，testHInH2O=未修正真空度 h(inH2O)，btInHg=试验站气压 Bt(inHg)。
 */
OTS_EXPORT double ots_astm_k1(double holeSizeMm, double testHInH2O, double btInHg) {
    if (!(btInHg > 0.0) || !ots_finite(btInHg) || !ots_finite(testHInH2O)) {
        return 0.0;
    }

    double holeInch = holeSizeMm / 25.4;
    const OtsAstmK1Entry* entry = &OTS_ASTM_K1_TABLE[0];
    double best = 0x1.fffffffffffffp+1023; /* DBL_MAX */
    int i;
    for (i = 0; i < 15; i++) {
        double delta = ots_abs(OTS_ASTM_K1_TABLE[i].holeInch - holeInch);
        if (delta < best) {
            best = delta;
            entry = &OTS_ASTM_K1_TABLE[i];
        }
    }

    double atmosphericInH2O = 0.4912 * btInHg;
    double r = (atmosphericInH2O - 0.03607 * testHInH2O) / atmosphericInH2O;
    double r2 = r * r;
    double denominator = r2 - entry->c;
    return ots_abs(denominator) < 1e-12 ? 0.0 : (entry->a * r2 - entry->b) / denominator;
}

/*
 * ASTM F558-21 风量（L/s）：
 * Q(CFM) = 21.844 * d(in)^2 * K1 * sqrt(CorrectH(inH2O))，再除以 2.11888 转 L/s。
 */
OTS_EXPORT double ots_astm_flow_lps(double holeSizeMm, double correctHInH2O, double k1) {
    if (!(holeSizeMm > 0.1) || !ots_finite(correctHInH2O) || correctHInH2O <= 0.0) {
        return 0.0;
    }

    double holeInch = holeSizeMm / 25.4;
    double qCfm = 21.844 * holeInch * holeInch * k1 * ots_sqrt(correctHInH2O);
    return qCfm / 2.11888;
}

/* ASTM F558-21 吸入功率 P2(W) = 0.117354 * Q(CFM) * CorrectH(inH2O)。 */
OTS_EXPORT double ots_astm_p2_w(double flowLps, double correctHInH2O) {
    return 0.117354 * (flowLps * 2.11888) * correctHInH2O;
}

/* 效率 eta = P2 / P1 * 100（P1 <= 0 时返回 0）。 */
OTS_EXPORT double ots_recompute_eta(double rawTestP2, double correctedInputPower) {
    if (correctedInputPower <= 0.0) {
        return 0.0;
    }
    return (rawTestP2 / correctedInputPower) * 100.0;
}

/* 供托管侧快速确认加载到的是本版本原生库。 */
OTS_EXPORT int ots_native_version(void) {
    return 0x00010000; /* 1.0.0 */
}
