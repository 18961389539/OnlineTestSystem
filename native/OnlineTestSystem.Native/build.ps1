#Requires -Version 7.0
<#
.SYNOPSIS
    编译 OnlineTestSystem.Native.dll（x64 Windows 原生库）。

.DESCRIPTION
    使用 clang + lld-link 以 x86_64-pc-windows-msvc 目标、/nodefaultlib 方式编译，
    生成不依赖 CRT 的最小原生 DLL。产物默认覆盖同目录下的 OnlineTestSystem.Native.dll。

    工具链查找顺序：
      1. -ToolchainDir 参数（目录内需有 clang.exe / lld-link.exe 或 lld.exe）
      2. 环境变量 OTS_LLVM_DIR
      3. PATH 中的 clang / lld-link
      4. 自动从 NuGet 下载 Stride.Dependencies.LLVM.Windows（缓存到 %TEMP%\ots-llvm-toolchain）
#>
[CmdletBinding()]
param(
    [string]$ToolchainDir,
    [string]$OutputPath
)

$ErrorActionPreference = 'Stop'
$scriptDir = $PSScriptRoot
$source = Join-Path $scriptDir 'OnlineTestSystem.Native.c'
if (-not $OutputPath) { $OutputPath = Join-Path $scriptDir 'OnlineTestSystem.Native.dll' }

function Resolve-Tool([string]$dir, [string]$name) {
    $path = Join-Path $dir "$name.exe"
    if (Test-Path $path) { return $path }
    return $null
}

function Resolve-Toolchain {
    $candidates = @()
    if ($ToolchainDir) { $candidates += $ToolchainDir }
    if ($env:OTS_LLVM_DIR) { $candidates += $env:OTS_LLVM_DIR }
    foreach ($dir in $candidates) {
        $clang = Resolve-Tool $dir 'clang'
        $lld = Resolve-Tool $dir 'lld-link'
        if (-not $lld) { $lld = Resolve-Tool $dir 'lld' }
        if ($clang -and $lld) { return @{ Clang = $clang; Lld = $lld; Dir = $dir } }
    }

    $clangCmd = Get-Command clang -ErrorAction SilentlyContinue
    $lldCmd = Get-Command lld-link -ErrorAction SilentlyContinue
    if ($clangCmd -and $lldCmd) {
        return @{ Clang = $clangCmd.Source; Lld = $lldCmd.Source; Dir = $null }
    }

    Write-Host '==> 未找到 clang/lld-link，下载 LLVM 工具链 NuGet 包（Stride.Dependencies.LLVM.Windows 2026.6.11）...'
    $cache = Join-Path $env:TEMP 'ots-llvm-toolchain'
    $binDir = Join-Path $cache 'tools\win-x64'
    $clangExe = Join-Path $binDir 'clang.exe'
    $lldLinkExe = Join-Path $binDir 'lld-link.exe'
    if (-not (Test-Path $clangExe) -or -not (Test-Path $lldLinkExe)) {
        $nupkg = Join-Path $cache 'llvm.nupkg'
        $zip = Join-Path $cache 'llvm.zip'
        New-Item -ItemType Directory $cache -Force | Out-Null
        $url = 'https://api.nuget.org/v3-flatcontainer/stride.dependencies.llvm.windows/2026.6.11/stride.dependencies.llvm.windows.2026.6.11.nupkg'
        $ProgressPreference = 'SilentlyContinue'
        Invoke-WebRequest $url -OutFile $nupkg -TimeoutSec 180
        Copy-Item $nupkg $zip -Force
        Expand-Archive $zip $cache -Force
        $lld = Join-Path $binDir 'lld.exe'
        if ((Test-Path $lld) -and -not (Test-Path $lldLinkExe)) {
            Copy-Item $lld $lldLinkExe -Force
        }
    }
    return @{ Clang = $clangExe; Lld = $lldLinkExe; Dir = $binDir }
}

$toolchain = Resolve-Toolchain
$work = Join-Path $env:TEMP ('ots-native-build-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $work -Force | Out-Null
try {
    $obj = Join-Path $work 'OnlineTestSystem.Native.obj'
    $tmpOut = Join-Path $work 'OnlineTestSystem.Native.dll'

    & $toolchain.Clang --target=x86_64-pc-windows-msvc -ffreestanding -fno-stack-protector -fno-math-errno -O2 -c $source -o $obj
    if ($LASTEXITCODE -ne 0) { throw "clang 编译失败（退出码 $LASTEXITCODE）。" }

    & $toolchain.Lld /dll /noentry /nodefaultlib /machine:x64 /export:ots_flow_lps /export:ots_astm_k1 /export:ots_astm_flow_lps /export:ots_astm_p2_w /export:ots_recompute_eta /export:ots_native_version $obj /out:$tmpOut
    if ($LASTEXITCODE -ne 0) { throw "lld-link 链接失败（退出码 $LASTEXITCODE）。" }

    Copy-Item $tmpOut $OutputPath -Force
    Write-Host "已生成原生库：$OutputPath"
}
finally {
    Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
}
