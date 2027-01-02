using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using OnlineTestSystem.Core.Services;

namespace OnlineTestSystem.LicenseTool;

/// <summary>
/// 离线授权发证工具：不随程序分发私钥。
///   show                                显示本机机器码并检查当前目录 license.json
///   keygen &lt;private-key.pem&gt; [--force]  生成新的 ECDSA P-256 密钥对（公钥需替换到程序；已有文件须显式 --force 才覆盖）
///   issue &lt;private-key.pem&gt; &lt;机器码&gt;     签发 license.json（可选 --holder/--expires/--out/--id）
///   verify &lt;license.json&gt; [--public-key] 用内嵌公钥校验授权文件是否适用于本机
/// </summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        try
        {
            if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
            {
                PrintHelp();
                return 0;
            }

            return args[0].ToLowerInvariant() switch
            {
                "show" => Show(args.Skip(1).ToArray()),
                "keygen" => Keygen(args.Skip(1).ToArray()),
                "issue" => Issue(args.Skip(1).ToArray()),
                "verify" => Verify(args.Skip(1).ToArray()),
                _ => Unknown(args[0])
            };
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("ERROR: " + ex.Message);
            return 1;
        }
    }

    private static void PrintHelp()
    {
        Console.WriteLine("OnlineTestSystem 离线授权工具");
        Console.WriteLine("  show [license.json]");
        Console.WriteLine("  keygen <private-key.pem> [--force]");
        Console.WriteLine("  issue <private-key.pem> <machine-code> [--holder <name>] [--expires yyyy-MM-dd] [--out <license.json>] [--id <id>]");
        Console.WriteLine("  verify <license.json> [--public-key <public-key.pem>]");
    }

    private static int Unknown(string command)
    {
        Console.Error.WriteLine($"Unknown command: {command}");
        PrintHelp();
        return 1;
    }

    private static int Show(string[] args)
    {
        string v3 = MachineCodeProvider.GetLocalMachineCodeV3();
        string v2 = MachineCodeProvider.GetLocalMachineCodeV2();
        string v1 = MachineCodeProvider.GetLocalMachineCode();
        Console.WriteLine($"本机机器码(V3，推荐用于新授权): {v3}");
        if (!MachineCodeProvider.MachineCodesEqual(v3, v2))
            Console.WriteLine($"机器码(V2，用于核对既有授权): {v2}");
        if (!MachineCodeProvider.MachineCodesEqual(v3, v1) && !MachineCodeProvider.MachineCodesEqual(v2, v1))
            Console.WriteLine($"旧版机器码(V1，仅用于核对旧授权): {v1}");

        // 显式传路径只认该文件；否则按 当前目录 → 默认数据目录（%ProgramData%\OnlineTestSystem）查找。
        string? configured = args.Length > 0 ? args[0] : null;
        string defaultDataRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "OnlineTestSystem");
        string licensePath = MachineBindingVerifier.ResolveLicensePath(configured, Environment.CurrentDirectory, defaultDataRoot);
        IReadOnlyList<string> statePaths = MachineBindingVerifier.GetLicenseStatePaths(defaultDataRoot);
        MachineLicenseValidationResult result = MachineBindingVerifier.VerifyFile(
            licensePath,
            machineCode: null,
            today: null,
            statePath: statePaths.Count > 0 ? statePaths[0] : null,
            publicKeyPem: null,
            additionalStatePaths: statePaths.Count > 1 ? statePaths.Skip(1).ToArray() : null,
            useRegistryState: true);
        Console.WriteLine($"授权文件: {licensePath}");
        Console.WriteLine(result.IsValid
            ? $"校验通过: {result.Message} Holder={result.Payload?.Holder} Expires={result.Payload?.ExpiresAt?.ToString("yyyy-MM-dd") ?? "never"}"
            : $"校验失败 [{result.ReasonCode}]: {result.Message}");
        return result.IsValid ? 0 : 2;
    }

    private static int Keygen(string[] args)
    {
        string? privatePath = null;
        bool force = false;
        foreach (string arg in args)
        {
            if (arg == "--force")
            {
                force = true;
                continue;
            }
            if (arg.StartsWith("--", StringComparison.Ordinal))
                throw new ArgumentException($"无法识别的参数: {arg}");
            if (privatePath != null)
                throw new ArgumentException("keygen 只接受一个私钥输出路径。");
            privatePath = Path.GetFullPath(arg);
        }
        if (privatePath == null)
            throw new ArgumentException("keygen 需要私钥输出路径（覆盖已有密钥需显式加 --force）。");

        // 私钥一旦被误覆盖就无法再签发与现有内嵌公钥匹配的授权，因此默认拒绝覆盖已有文件。
        if (File.Exists(privatePath) && !force)
            throw new IOException(
                $"私钥文件已存在，拒绝覆盖: {privatePath}\n" +
                "如果这是正在使用的发证私钥，直接覆盖会让之前签发的授权与新公钥不匹配；请先备份或换一个路径。\n" +
                "确认要生成新密钥对时请显式加 --force。");

        Directory.CreateDirectory(Path.GetDirectoryName(privatePath)!);

        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        File.WriteAllText(privatePath, key.ExportPkcs8PrivateKeyPem(), new UTF8Encoding(false));
        string publicPem = key.ExportSubjectPublicKeyInfoPem();
        Console.WriteLine($"私钥已写入: {privatePath}");
        Console.WriteLine("请妥善保存私钥，切勿提交到代码仓库或随程序分发。");
        Console.WriteLine("公钥（替换 MachineBindingVerifier.PublicKeyPem）:");
        Console.WriteLine(publicPem);
        return 0;
    }

    private static int Issue(string[] args)
    {
        if (args.Length < 2)
            throw new ArgumentException("issue 需要 <private-key.pem> <machine-code>。");
        string privatePath = Path.GetFullPath(args[0]);
        string machineCode = MachineCodeProvider.CanonicalizeMachineCode(args[1]);
        if (machineCode.Length == 0)
            throw new ArgumentException("机器码不能为空。");

        string holder = string.Empty;
        string licenseId = $"LIC-{DateTime.Now:yyyyMMdd}-{Guid.NewGuid():N}"[..21];
        DateOnly? expires = null;
        string outPath = Path.Combine(Environment.CurrentDirectory, MachineBindingVerifier.DefaultLicenseFileName);

        for (int i = 2; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--holder" when i + 1 < args.Length:
                    holder = args[++i];
                    break;
                case "--expires" when i + 1 < args.Length:
                    expires = DateOnly.ParseExact(args[++i], "yyyy-MM-dd", CultureInfo.InvariantCulture);
                    break;
                case "--out" when i + 1 < args.Length:
                    outPath = Path.GetFullPath(args[++i]);
                    break;
                case "--id" when i + 1 < args.Length:
                    licenseId = args[++i];
                    break;
                default:
                    throw new ArgumentException($"无法识别的参数: {args[i]}");
            }
        }

        string privatePem = File.ReadAllText(privatePath, Encoding.UTF8);
        using ECDsa key = ECDsa.Create();
        key.ImportFromPem(privatePem);

        var payload = new MachineLicensePayload
        {
            Version = MachineLicenseCodec.CurrentVersion,
            MachineCode = machineCode,
            Holder = holder.Trim(),
            LicenseId = licenseId,
            IssuedAt = DateOnly.FromDateTime(DateTime.Now),
            ExpiresAt = expires
        };
        string json = MachineLicenseCodec.CreateSignedLicense(payload, key);
        Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
        File.WriteAllText(outPath, json, new UTF8Encoding(false));

        // 立即用内嵌公钥自检，避免把私钥/公钥不匹配的授权发出去。
        MachineLicenseValidationResult check = MachineLicenseCodec.Verify(
            json, machineCode, MachineBindingVerifier.PublicKeyPem, payload.IssuedAt);
        if (!check.IsValid)
        {
            Console.Error.WriteLine($"WARN: 已写出授权，但用当前程序内嵌公钥校验失败 [{check.ReasonCode}]: {check.Message}");
            Console.Error.WriteLine("请确认签发的私钥与程序内嵌公钥配对。");
            return 3;
        }

        Console.WriteLine($"授权已签发: {outPath}");
        Console.WriteLine($"机器码: {payload.MachineCode}  持有人: {(payload.Holder.Length == 0 ? "-" : payload.Holder)}  " +
                          $"有效期: {(payload.ExpiresAt is { } e ? e.ToString("yyyy-MM-dd") : "永久")}  编号: {payload.LicenseId}");
        return 0;
    }

    private static int Verify(string[] args)
    {
        if (args.Length < 1)
            throw new ArgumentException("verify 需要 <license.json>。");
        string licensePath = Path.GetFullPath(args[0]);
        string publicKey = MachineBindingVerifier.PublicKeyPem;
        for (int i = 1; i < args.Length; i++)
        {
            if (args[i] == "--public-key" && i + 1 < args.Length)
                publicKey = File.ReadAllText(Path.GetFullPath(args[++i]), Encoding.UTF8);
        }

        string defaultDataRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "OnlineTestSystem");
        IReadOnlyList<string> statePaths = MachineBindingVerifier.GetLicenseStatePaths(defaultDataRoot);
        MachineLicenseValidationResult result = MachineBindingVerifier.VerifyFile(
            licensePath,
            machineCode: null,
            today: null,
            statePath: statePaths.Count > 0 ? statePaths[0] : null,
            publicKeyPem: publicKey,
            additionalStatePaths: statePaths.Count > 1 ? statePaths.Skip(1).ToArray() : null,
            useRegistryState: true);
        Console.WriteLine($"本机机器码(V3): {MachineCodeProvider.GetLocalMachineCodeV3()}");
        if (result.IsValid)
        {
            Console.WriteLine($"VALID: {result.Message} Holder={result.Payload?.Holder} " +
                              $"Expires={result.Payload?.ExpiresAt?.ToString("yyyy-MM-dd") ?? "never"}");
            return 0;
        }
        Console.WriteLine($"INVALID [{result.ReasonCode}]: {result.Message}");
        return 2;
    }
}
