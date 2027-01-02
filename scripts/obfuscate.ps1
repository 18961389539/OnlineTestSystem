#Requires -Version 7.0
<#
.SYNOPSIS
    构建 Release、混淆/保护程序集并发布为单文件可执行程序（默认框架依赖 win-x64）。

.DESCRIPTION
    流程：dotnet build（Release, RID）→ Obfuscar（重命名 + 字符串加密）→
    ConfuserEx（控制流/引用代理/常量/反调试/反转储/反篡改）→
    dotnet publish（PublishSingleFile 单文件，原生库自解压）→
    组装干净的发布目录（不含 *.pdb、license.json、Mapping.txt）。
    Mapping.txt 单独输出到 artifacts\obfuscated-mapping\，含原始名称映射，严禁外发。

.PARAMETER Configuration
    构建配置，默认 Release。混淆发布请勿改成 Debug。

.PARAMETER OutputDir
    最终发布目录，默认 artifacts\obfuscated。

.PARAMETER MappingDir
    名称映射输出目录，默认 artifacts\obfuscated-mapping。

.PARAMETER Runtime
    发布 RID，默认 win-x64。

.PARAMETER SelfContained
    自包含发布（把 .NET 运行时与 WPF 一并打进单文件 exe，体积更大、无需目标机预装 .NET 8 桌面运行时）。
    默认框架依赖（目标机需安装 .NET 8 Desktop Runtime）。

.PARAMETER NoSingleFile
    不做单文件打包，输出普通目录布局（仅排错对比用）。

.PARAMETER SkipBuild
    跳过 dotnet build，直接使用现有 Release 输出做混淆与发布。

.PARAMETER SkipConfuserEx
    只执行 Obfuscar（命名混淆 + 字符串加密），跳过 ConfuserEx 运行时保护。仅用于排错对比。

.EXAMPLE
    pwsh scripts\obfuscate.ps1

.EXAMPLE
    pwsh scripts\obfuscate.ps1 -SelfContained
#>
[CmdletBinding()]
param(
    [string]$Configuration = 'Release',
    [string]$OutputDir = 'artifacts\obfuscated',
    [string]$MappingDir = 'artifacts\obfuscated-mapping',
    [string]$Runtime = 'win-x64',
    [switch]$SelfContained,
    [switch]$NoSingleFile,
    [switch]$SkipBuild,
    [switch]$SkipConfuserEx
)

$ErrorActionPreference = 'Stop'
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$project = 'src\OnlineTestSystem.Wpf\OnlineTestSystem.Wpf.csproj'
$configTemplate = Join-Path $repoRoot 'obfuscar.xml'
$confuserConfigTemplate = Join-Path $repoRoot 'confuser.crproj'
$confuserExe = Join-Path $repoRoot 'tools\ConfuserEx\Confuser.CLI.exe'
$obfuscatedAssemblies = @(
    'OnlineTestSystem.Core.dll',
    'OnlineTestSystem.Data.dll',
    'OnlineTestSystem.Hardware.dll',
    'OnlineTestSystem.Wpf.dll'
)

function Resolve-DotnetSdk {
    $candidates = @(
        (Get-Command dotnet -ErrorAction SilentlyContinue).Source,
        (Join-Path $env:USERPROFILE '.dotnet\dotnet.exe'),
        (Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet\dotnet.exe')
    )
    foreach ($candidate in $candidates) {
        if ([string]::IsNullOrWhiteSpace($candidate) -or -not (Test-Path $candidate)) { continue }
        $sdks = & $candidate --list-sdks 2>$null
        if ($LASTEXITCODE -eq 0 -and $sdks) { return $candidate }
    }
    throw '未找到可用的 .NET SDK（dotnet --list-sdks 为空）。请先安装 .NET 8 SDK。'
}

function Resolve-SharedRuntimeDir([string]$framework) {
    $roots = @(
        (Join-Path $env:ProgramFiles 'dotnet\shared'),
        (Join-Path $env:USERPROFILE '.dotnet\shared'),
        (Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet\shared')
    )
    $versions = foreach ($root in $roots) {
        $fwDir = Join-Path $root $framework
        if (-not (Test-Path $fwDir)) { continue }
        Get-ChildItem $fwDir -Directory |
            Where-Object { $_.Name -match '^8\.' } |
            Sort-Object { [version]$_.Name } -Descending |
            Select-Object -First 1
    }
    $best = $versions | Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
    if (-not $best) { throw "未找到 .NET 8 运行时目录：$framework" }
    return $best.FullName
}

Push-Location $repoRoot
$workDir = Join-Path ([IO.Path]::GetTempPath()) ('ots-obfuscate-' + [guid]::NewGuid().ToString('N'))
$restoreList = New-Object System.Collections.Generic.List[hashtable]
try {
    $dotnet = Resolve-DotnetSdk
    Write-Host "使用 dotnet: $dotnet"
    $selfContainedFlag = if ($SelfContained) { 'true' } else { 'false' }

    if (-not $SkipBuild) {
        Write-Host "==> 构建 $Configuration ($Runtime, self-contained=$selfContainedFlag)..."
        & $dotnet build $project -c $Configuration -r $Runtime --self-contained $selfContainedFlag --nologo -v:minimal
        if ($LASTEXITCODE -ne 0) { throw "dotnet build 失败（退出码 $LASTEXITCODE）。" }
    }

    $inPath = Join-Path $repoRoot "src\OnlineTestSystem.Wpf\bin\$Configuration\net8.0-windows\$Runtime"
    if (-not (Test-Path (Join-Path $inPath 'OnlineTestSystem.Wpf.dll'))) {
        throw "未找到构建输出：$inPath"
    }

    $outDir = [IO.Path]::GetFullPath((Join-Path $repoRoot $OutputDir))
    $mapDir = [IO.Path]::GetFullPath((Join-Path $repoRoot $MappingDir))
    $rawOut = Join-Path $workDir 'raw'

    Write-Host '==> 准备 Obfuscar 配置...'
    if (-not (Test-Path $configTemplate)) { throw "缺少混淆配置：$configTemplate" }
    $xmlEscape = { param($s) [System.Security.SecurityElement]::Escape($s) }

    $config = Get-Content $configTemplate -Raw
    $config = [regex]::Replace(
        $config,
        '<Var name="InPath" value="[^"]*" />',
        ('<Var name="InPath" value="' + (& $xmlEscape $inPath) + '" />'))
    $config = [regex]::Replace(
        $config,
        '<Var name="OutPath" value="[^"]*" />',
        ('<Var name="OutPath" value="' + (& $xmlEscape $rawOut) + '" />'))

    # 动态定位本机 .NET 8 运行时，替换模板里的版本号目录。
    $desktopRuntime = Resolve-SharedRuntimeDir 'Microsoft.WindowsDesktop.App'
    $coreRuntime = Resolve-SharedRuntimeDir 'Microsoft.NETCore.App'
    $config = [regex]::Replace(
        $config,
        '(?m)^[ \t]*<AssemblySearchPath path="[^"]*Microsoft\.(?:WindowsDesktop|NETCore)\.App[^"]*" />\r?\n',
        '')
    $runtimePaths = @($desktopRuntime, $coreRuntime) |
        ForEach-Object { '  <AssemblySearchPath path="' + (& $xmlEscape $_) + '" />' }
    $config = $config.Replace(
        '<AssemblySearchPath path="$(InPath)" />',
        (@('  <AssemblySearchPath path="$(InPath)" />') + $runtimePaths) -join "`r`n")

    New-Item -ItemType Directory $workDir -Force | Out-Null
    $tempConfig = Join-Path $workDir 'obfuscar.generated.xml'
    Set-Content -Path $tempConfig -Value $config -Encoding utf8NoBOM

    Write-Host '==> 还原本地工具并执行 Obfuscar...'
    & $dotnet tool restore --tool-manifest (Join-Path $repoRoot '.config\dotnet-tools.json') | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'dotnet tool restore 失败，无法还原 Obfuscar 本地工具。' }

    & $dotnet obfuscar.console $tempConfig -v:minimal
    if ($LASTEXITCODE -ne 0) { throw "Obfuscar 混淆失败（退出码 $LASTEXITCODE）。" }

    foreach ($name in $obfuscatedAssemblies) {
        if (-not (Test-Path (Join-Path $rawOut $name))) { throw "Obfuscar 未产出：$name" }
    }

    $dllSource = $rawOut
    if (-not $SkipConfuserEx) {
        if (-not (Test-Path $confuserExe)) { throw "缺少 ConfuserEx 工具：$confuserExe（见 tools\ConfuserEx\README.md）" }
        if (-not (Test-Path $confuserConfigTemplate)) { throw "缺少 ConfuserEx 配置：$confuserConfigTemplate" }

        Write-Host '==> 执行 ConfuserEx 运行时保护...'
        # ConfuserEx 需要完整依赖目录来解析 WPF/第三方类型：复制发布输出并把 4 个程序集替换为 Obfuscar 结果。
        $ceStage = Join-Path $workDir 'confuser-in'
        $ceOut = Join-Path $workDir 'confuser-out'
        New-Item -ItemType Directory $ceStage,$ceOut -Force | Out-Null
        Copy-Item (Join-Path $inPath '*') $ceStage -Recurse -Force
        foreach ($name in $obfuscatedAssemblies) {
            Copy-Item (Join-Path $rawOut $name) (Join-Path $ceStage $name) -Force
        }

        $ceConfig = Get-Content $confuserConfigTemplate -Raw
        $ceConfig = [regex]::Replace(
            $ceConfig,
            'baseDir="[^"]*"',
            ('baseDir="' + (& $xmlEscape $ceStage) + '"'))
        $ceConfig = [regex]::Replace(
            $ceConfig,
            'outputDir="[^"]*"',
            ('outputDir="' + (& $xmlEscape $ceOut) + '"'))
        $tempCeConfig = Join-Path $workDir 'confuser.generated.crproj'
        Set-Content -Path $tempCeConfig -Value $ceConfig -Encoding utf8NoBOM

        $ceLog = Join-Path $workDir 'confuser.log'
        & $confuserExe -n $tempCeConfig *> $ceLog
        if ($LASTEXITCODE -ne 0) {
            Get-Content $ceLog -Tail 40 | Out-Host
            throw "ConfuserEx 保护失败（退出码 $LASTEXITCODE）。"
        }
        foreach ($name in $obfuscatedAssemblies) {
            if (-not (Test-Path (Join-Path $ceOut $name))) { throw "ConfuserEx 未产出：$name" }
        }
        $dllSource = $ceOut
    }
    else {
        Write-Host '==> 已跳过 ConfuserEx（-SkipConfuserEx）'
    }

    Remove-Item $outDir -Recurse -Force -ErrorAction SilentlyContinue
    Remove-Item $mapDir -Recurse -Force -ErrorAction SilentlyContinue
    New-Item -ItemType Directory $outDir -Force | Out-Null
    New-Item -ItemType Directory $mapDir -Force | Out-Null

    if ($NoSingleFile) {
        Write-Host '==> 组装普通发布目录（-NoSingleFile）...'
        Copy-Item (Join-Path $inPath '*') $outDir -Recurse -Force
        foreach ($name in $obfuscatedAssemblies) {
            Copy-Item (Join-Path $dllSource $name) (Join-Path $outDir $name) -Force
        }
    }
    else {
        Write-Host '==> 准备单文件发布输入（注入保护后的程序集）...'
        # dotnet publish --no-build 会从各项目自己的 bin 目录读取程序集；临时替换为保护后的版本，发布后恢复。
        $protectedTargets = @(
            @{ Source = (Join-Path $dllSource 'OnlineTestSystem.Core.dll'); Target = (Join-Path $repoRoot "src\OnlineTestSystem.Core\bin\$Configuration\net8.0\OnlineTestSystem.Core.dll") },
            @{ Source = (Join-Path $dllSource 'OnlineTestSystem.Data.dll'); Target = (Join-Path $repoRoot "src\OnlineTestSystem.Data\bin\$Configuration\net8.0\OnlineTestSystem.Data.dll") },
            @{ Source = (Join-Path $dllSource 'OnlineTestSystem.Hardware.dll'); Target = (Join-Path $repoRoot "src\OnlineTestSystem.Hardware\bin\$Configuration\net8.0\OnlineTestSystem.Hardware.dll") },
            @{ Source = (Join-Path $dllSource 'OnlineTestSystem.Wpf.dll'); Target = (Join-Path $inPath 'OnlineTestSystem.Wpf.dll') },
            @{ Source = (Join-Path $dllSource 'OnlineTestSystem.Core.dll'); Target = (Join-Path $inPath 'OnlineTestSystem.Core.dll') },
            @{ Source = (Join-Path $dllSource 'OnlineTestSystem.Data.dll'); Target = (Join-Path $inPath 'OnlineTestSystem.Data.dll') },
            @{ Source = (Join-Path $dllSource 'OnlineTestSystem.Hardware.dll'); Target = (Join-Path $inPath 'OnlineTestSystem.Hardware.dll') }
        )
        $backupDir = Join-Path $workDir 'backup'
        New-Item -ItemType Directory $backupDir -Force | Out-Null
        $idx = 0
        foreach ($entry in $protectedTargets) {
            if (-not (Test-Path $entry.Target)) { throw "单文件发布前找不到目标程序集：$($entry.Target)" }
            $backup = Join-Path $backupDir ("{0}-{1}" -f $idx, (Split-Path $entry.Target -Leaf))
            Copy-Item $entry.Target $backup -Force
            $restoreList.Add(@{ Backup = $backup; Target = $entry.Target })
            Copy-Item $entry.Source $entry.Target -Force
            $idx++
        }

        $publishOut = Join-Path $workDir 'publish'
        Write-Host "==> 单文件发布（PublishSingleFile=true, self-contained=$selfContainedFlag）..."
        & $dotnet publish $project -c $Configuration -r $Runtime --self-contained $selfContainedFlag `
            -p:PublishSingleFile=true --no-build --nologo -v:minimal -o $publishOut
        if ($LASTEXITCODE -ne 0) { throw "dotnet publish 失败（退出码 $LASTEXITCODE）。" }

        Copy-Item (Join-Path $publishOut '*') $outDir -Recurse -Force
        if (-not (Test-Path (Join-Path $outDir 'OnlineTestSystem.Wpf.exe'))) {
            throw '单文件发布产物缺少 OnlineTestSystem.Wpf.exe。'
        }
        $looseAssemblies = @(Get-ChildItem $outDir -Filter 'OnlineTestSystem.*.dll' -ErrorAction SilentlyContinue)
        if ($looseAssemblies.Count -gt 0) {
            throw "单文件发布产物仍包含散落的托管/原生程序集：$($looseAssemblies.Name -join ', ')"
        }
    }

    # 发布包不带调试符号、不带开发机授权、不带混淆映射。
    Get-ChildItem $outDir -Recurse -Force -Include '*.pdb', 'license.json', 'Mapping.txt' |
        Remove-Item -Force -ErrorAction SilentlyContinue
    Copy-Item (Join-Path $rawOut 'Mapping.txt') (Join-Path $mapDir 'Mapping.txt') -Force

    # 发布前自检：关键目录中不得夹带敏感/调试文件。
    $leaks = @(Get-ChildItem $outDir -Recurse -Force -Include '*.pdb', 'license.json', 'Mapping.txt')
    if ($leaks.Count -gt 0) {
        throw "发布目录仍包含不应分发的文件：$($leaks.FullName -join ', ')"
    }

    $total = (Get-ChildItem $outDir -Recurse -Force -File | Measure-Object Length -Sum).Sum
    Write-Host ''
    Write-Host "混淆发布完成：$outDir"
    Write-Host ("  文件数: {0}，总大小: {1:N1} MB" -f (Get-ChildItem $outDir -Recurse -Force -File).Count, ($total / 1MB))
    Get-ChildItem $outDir -Force | Select-Object Name, @{n = 'MB'; e = { [math]::Round($_.Length / 1MB, 1) } } |
        Format-Table -AutoSize | Out-String -Width 200 | Write-Host
    Write-Host "  名称映射（仅内部排错，严禁外发）: $(Join-Path $mapDir 'Mapping.txt')"
}
finally {
    # 恢复被临时替换的项目构建输出，避免后续 -SkipBuild 对已保护程序集二次混淆。
    foreach ($entry in $restoreList) {
        try { Copy-Item $entry.Backup $entry.Target -Force -ErrorAction SilentlyContinue } catch { }
    }
    Pop-Location
    Remove-Item $workDir -Recurse -Force -ErrorAction SilentlyContinue
}
