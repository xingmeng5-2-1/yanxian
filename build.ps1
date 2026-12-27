#Requires -Version 7.0
<#
  在 Windows x64 下从源码构建沿线。无需管理员权限，不安装、不执行构建产物。
  pwsh -NoProfile -File .\build.ps1
  -PortableOnly  只生成独立启动器，不构建安装器
  -Offline       禁止联网；需提前备齐 build/cache/ 下的五个文件
#>
[CmdletBinding()]
param([switch]$PortableOnly,[switch]$Offline)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
if (!$IsWindows -or ![Environment]::Is64BitProcess) { throw '请使用 Windows x64 版 PowerShell 7。' }

$source = Join-Path $PSScriptRoot 'src'
$root   = Join-Path $PSScriptRoot 'build'
$cache  = Join-Path $root 'cache'
$obj    = Join-Path $root 'obj'
$run    = Join-Path $root 'runtime'
$dist   = Join-Path $root 'dist'
foreach ($dir in $cache,$obj,$run,$dist) { [void][IO.Directory]::CreateDirectory($dir) }
$utf8 = [Text.UTF8Encoding]::new($false,$true)
$version = [IO.File]::ReadAllText("$PSScriptRoot\VERSION",$utf8).Trim()
if ($version -notmatch '^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$') { throw 'VERSION 应为三段版本号，例如 2.1.0。' }
$versionFile = "$obj\Version.cs"
[IO.File]::WriteAllText($versionFile,'[assembly:System.Reflection.AssemblyVersion("'+$version+'.0")]',$utf8)

# 找到同时提供 MSVC x64 和 Roslyn 的工具集，以及配套的 Windows SDK。
$pf = [Environment]::GetFolderPath('ProgramFilesX86')
$vswhere = Join-Path $pf 'Microsoft Visual Studio\Installer\vswhere.exe'
if (!(Test-Path -LiteralPath $vswhere)) { throw '请安装 Visual Studio Build Tools（C++ 及 .NET 桌面开发）。' }
$vs = & $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 Microsoft.Component.MSBuild -property installationPath
if (!$vs) { throw '未找到提供 MSVC x64 和 MSBuild 的 Visual Studio。' }
$csc = "$vs\MSBuild\Current\Bin\Roslyn\csc.exe"
$vc = Get-ChildItem -LiteralPath "$vs\VC\Tools\MSVC" -Directory |
    Where-Object { Test-Path -LiteralPath "$($_.FullName)\bin\Hostx64\x64\cl.exe" } |
    Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1 -ExpandProperty FullName
$sdk = Join-Path $pf 'Windows Kits\10'
$ver = Get-ChildItem -LiteralPath "$sdk\Lib" -Directory |
    Where-Object { (Test-Path -LiteralPath "$($_.FullName)\um\x64\ws2_32.lib") -and
                   (Test-Path -LiteralPath "$($_.FullName)\ucrt\x64\libucrt.lib") -and
                   (Test-Path -LiteralPath "$sdk\Include\$($_.Name)\um\Windows.h") } |
    Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1 -ExpandProperty Name
$fx = "$env:windir\Microsoft.NET\Framework64\v4.0.30319"
if (!$vc -or !$ver -or !(Test-Path -LiteralPath $csc) -or !(Test-Path -LiteralPath "$fx\WPF\PresentationFramework.dll")) {
    throw '需要 MSVC x64、Windows 10/11 SDK、Roslyn 和 .NET Framework 4.8 WPF。'
}

function Digest([string]$Path) {
    (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash
}

function Get-Dependency([string]$Name,[string]$Url,[string]$Hash) {
    $dest = Join-Path $cache $Name
    if (!(Test-Path -LiteralPath $dest -PathType Leaf)) {
        if ($Offline) { throw "离线构建缺少 $dest" }
        $temp = "$dest.$([guid]::NewGuid().ToString('N')).tmp"
        Write-Host "下载 $Name"
        try {
            Invoke-WebRequest -Uri $Url -OutFile $temp -MaximumRedirection 6 -MaximumRetryCount 2 -RetryIntervalSec 2
            if ((Digest $temp) -ne $Hash) { throw "下载文件 SHA256 不匹配：$Name" }
            [IO.File]::Move($temp,$dest)
        } finally {
            if ([IO.File]::Exists($temp)) { [IO.File]::Delete($temp) }
        }
    }
    if ((Digest $dest) -ne $Hash) { throw "缓存文件 SHA256 不匹配：$dest。请移除损坏文件再试。" }
    return $dest
}

# 只提取固定名称的条目，不将不受控的归档路径拼到输出目录。
function Expand-Selected([string]$Archive,[hashtable]$Entries) {
    $z = [IO.Compression.ZipFile]::OpenRead($Archive)
    try {
        foreach ($pair in $Entries.GetEnumerator()) {
            $entry = $z.GetEntry($pair.Key)
            if (!$entry) { throw "$Archive 中没有 $($pair.Key)" }
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry,$pair.Value,$true)
        }
    } finally { $z.Dispose() }
}

$driver = Get-Dependency 'WinDivert-2.2.2-A.zip' 'https://github.com/basil00/WinDivert/releases/download/v2.2.2/WinDivert-2.2.2-A.zip' '63CB41763BB4B20F600B6DE04E991A9C2BE73279E317D4D82F237B150C5F3F15'
$parser = Get-Dependency 'yamldotnet.16.3.0.nupkg' 'https://api.nuget.org/v3-flatcontainer/yamldotnet/16.3.0/yamldotnet.16.3.0.nupkg' 'E068BCC1243C46C8BFDFE2F27A026BFFF03CDE7C67D9F37C2CDD70BD24A9DFD4'
$core = Get-Dependency 'mihomo-windows-amd64-compatible-v1.19.36.zip' 'https://github.com/MetaCubeX/mihomo/releases/download/v1.19.36/mihomo-windows-amd64-compatible-v1.19.36.zip' 'DB4F54DE11EBC2E8DCFEB1FE5BEE722A4CDCAFE66C5F79FC652A55AD98911609'
$yamlLicense = Get-Dependency 'YamlDotNet-LICENSE.txt' 'https://raw.githubusercontent.com/aaubry/YamlDotNet/v16.3.0/LICENSE.txt' 'DAEA8B7F1B2BAB48EA12AD50B0CE91634669D99D7DD0CB64AED8DFFEEEF69ED3'
$coreLicense = Get-Dependency 'Mihomo-LICENSE.txt' 'https://raw.githubusercontent.com/MetaCubeX/mihomo/v1.19.36/LICENSE' '3972DC9744F6499F0F9B2DBF76696F2AE7AD8AF9B23DDE66D6AF86C9DFB36986'

Expand-Selected $driver @{
    'WinDivert-2.2.2-A/x64/WinDivert.lib'   = "$obj\WinDivert.lib"
    'WinDivert-2.2.2-A/x64/WinDivert.dll'   = "$run\WinDivert.dll"
    'WinDivert-2.2.2-A/x64/WinDivert64.sys' = "$run\WinDivert64.sys"
}
$yaml = "$obj\YamlDotNet.dll"
Expand-Selected $parser @{ 'lib/net47/YamlDotNet.dll' = $yaml }
Expand-Selected $core @{ 'mihomo-windows-amd64-compatible.exe' = "$run\Yanxian.Mihomo.exe" }
Copy-Item -LiteralPath $yamlLicense,$coreLicense,"$source\Sources.txt" -Destination $run -Force
Copy-Item -LiteralPath "$source\upstream\LICENSE" -Destination "$run\ProxyBridge-LICENSE.txt" -Force
Copy-Item -LiteralPath "$source\driver\LICENSE" -Destination "$run\WinDivert-LICENSE.txt" -Force

# 只修改用于本次编译的临时副本。兼容 Windows checkout 自动转换的 CRLF。
$raw = [IO.File]::ReadAllText("$source\upstream\ProxyBridge.c",$utf8).Replace([Environment]::NewLine,[string][char]10)
$sha = [Security.Cryptography.SHA256]::Create()
try { $upstreamHash = [BitConverter]::ToString($sha.ComputeHash($utf8.GetBytes($raw))).Replace('-','') }
finally { $sha.Dispose() }
if ($upstreamHash -ne '923393896FFBA01CF1A1653C4F9C1C027C1362599CE1BB0A4B715566BB731770') {
    throw 'ProxyBridge.c 已改变，请先检查下述适配逻辑是否仍匹配。'
}
# 移除上游的防火墙写入逻辑。
$raw = [regex]::Replace($raw,'(?s)// Windows Firewall rule for the relay\..*?(?=PROXYBRIDGE_API BOOL ProxyBridge_Start\()', "// Local build: never write Windows Firewall settings." + [Environment]::NewLine)
$raw = [regex]::Replace($raw,'(?m)^    g_fw_thread = CreateThread[^\r\n]+','')
$raw = [regex]::Replace($raw,'(?s)    if \(g_fw_thread != NULL\).*?(?=    // Close every live relay)','')
if ($raw -match 'fw_ensure_thread|netsh.exe|g_fw_thread' -or $raw -notmatch 'BOOL ProxyBridge_Start\(') { throw '防火墙适配失败。' }
# 未启用流量日志时只收集匿名计数；不在已建立的 TCP 连接中途插入重定向。
$marker = 'if (n < max) n += udp_flows_snapshot(out + n, max - n);'
if (!$raw.Contains($marker)) { throw '未找到统计入口。' }
$raw = $raw.Replace($marker,$marker+[Environment]::NewLine+'    if (!g_traffic_logging_enabled) return n;')
$raw = [regex]::Replace($raw,'(?s)(// Teardown of an untracked flow:.*?|// Teardown of a flow we are not tracking:.*?)if \(tcp_header->Fin \|\| tcp_header->Rst\)', '$1if (!tcp_header->Syn || tcp_header->Ack || tcp_header->Fin || tcp_header->Rst)')
if (([regex]::Matches($raw,'if \(!tcp_header->Syn \|\| tcp_header->Ack \|\| tcp_header->Fin')).Count -ne 2) { throw 'TCP 连接保护适配失败。' }
[IO.File]::WriteAllText("$obj\ProxyBridge.c",$raw,$utf8)

$modules = @(Get-ChildItem -LiteralPath "$source\upstream" -File -Filter 'pb_*.c' | Sort-Object Name | ForEach-Object { $_.FullName })
$oldInclude,$oldLib = $env:INCLUDE,$env:LIB
Push-Location -LiteralPath $obj
try {
    $env:INCLUDE = "$vc\include;$sdk\Include\$ver\ucrt;$sdk\Include\$ver\shared;$sdk\Include\$ver\um"
    $env:LIB = "$vc\lib\x64;$sdk\Lib\$ver\ucrt\x64;$sdk\Lib\$ver\um\x64"
    & "$vc\bin\Hostx64\x64\cl.exe" /nologo /utf-8 /O2 /MT /W3 /GS /guard:cf /D_WIN32_WINNT=0x0601 /DNDEBUG /DPROXYBRIDGE_EXPORTS "/I$source\upstream" "/I$source\driver" /LD ProxyBridge.c @modules /link /GUARD:CF /OPT:REF /RELEASE /DYNAMICBASE /NXCOMPAT /IMPLIB:LocalRoute.lib "/OUT:$run\LocalRoute.dll" WinDivert.lib ws2_32.lib iphlpapi.lib advapi32.lib
    if ($LASTEXITCODE) { throw "LocalRoute 编译失败 ($LASTEXITCODE)" }
} finally {
    $env:INCLUDE,$env:LIB = $oldInclude,$oldLib
    Pop-Location
}

# 新构建的引擎及驱动摘要写进中继；再把中继及所有内嵌文件摘要写进启动器。
$conf = 'internal static class Pinned { public const string Core="'+(Digest "$run\LocalRoute.dll")+'", Library="'+(Digest "$run\WinDivert.dll")+'", Driver="'+(Digest "$run\WinDivert64.sys")+'"; }'
[IO.File]::WriteAllText("$obj\Digests.cs",$conf,$utf8)
$common = @('/nologo','/platform:x64','/target:winexe','/optimize+','/utf8output','/codepage:65001','/langversion:latest','/deterministic+','/r:System.dll','/r:System.Core.dll','/r:System.Xml.dll','/r:System.Security.dll','/r:System.Drawing.dll')
$wpf = @("/r:$fx\WPF\PresentationCore.dll","/r:$fx\WPF\PresentationFramework.dll","/r:$fx\WPF\WindowsBase.dll","/r:$fx\System.Xaml.dll")
Copy-Item -LiteralPath "$source\icon.ps1" -Destination "$obj\icon.ps1" -Force
& "$obj\icon.ps1"
$icon = "$obj\Line.ico"

Push-Location -LiteralPath $source
try {
    & $csc @common /win32manifest:relay.manifest "/out:$run\RouteAgent.exe" Shared.cs Agent.cs "$obj\Digests.cs" $versionFile
    if ($LASTEXITCODE) { throw "RouteAgent 编译失败 ($LASTEXITCODE)" }

    & $csc @common @wpf /win32manifest:app.manifest "/out:$run\Yanxian.Update.exe" UpdateFiles.cs UpdateWorker.cs $versionFile
    if ($LASTEXITCODE) { throw "更新组件编译失败 ($LASTEXITCODE)" }

    $items = @('LocalRoute.dll','WinDivert.dll','WinDivert64.sys','RouteAgent.exe','Yanxian.Mihomo.exe','Yanxian.Update.exe','WinDivert-LICENSE.txt','ProxyBridge-LICENSE.txt','Mihomo-LICENSE.txt','YamlDotNet-LICENSE.txt','Sources.txt')
    $hashes = ($items | ForEach-Object { '{"'+$_+'","'+(Digest "$run\$_")+'"}' }) -join ','
    $code = 'using System.Collections.Generic; internal static class Payload { internal static readonly Dictionary<string,string> Digests = new Dictionary<string,string>{'+$hashes+'}; } internal static class PinnedHost{ public const string Hash="'+(Digest "$run\RouteAgent.exe")+'"; }'
    [IO.File]::WriteAllText("$obj\Payload.cs",$code,$utf8)
    $zip = "$obj\runtime.zip"
    $file = [IO.File]::Create($zip)
    try {
        $z = [IO.Compression.ZipArchive]::new($file,[IO.Compression.ZipArchiveMode]::Create)
        try {
            foreach ($item in $items) {
                [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($z,"$run\$item",$item,[IO.Compression.CompressionLevel]::Optimal)
            }
        } finally { $z.Dispose() }
    } finally { $file.Dispose() }

    # WPF 的 clr-namespace 引用需要保留这一程序集名称，仅在分发时重命名文件。
    $exe = "$obj\沿线启动器.exe"
    & $csc @common @wpf /define:ALONG_DESKTOP /win32manifest:app.manifest "/win32icon:$icon" "/out:$exe" /r:System.Web.dll /r:System.Web.Extensions.dll /r:System.IO.Compression.dll /r:System.Net.Http.dll "/r:$yaml" "/resource:$yaml,YamlDotNet.dll" "/resource:$zip,runtime.zip" /resource:Main.xaml,Main.xaml /resource:Nodes.xaml,Nodes.xaml /resource:About.xaml,About.xaml "/resource:$icon,Line.ico" Shared.cs Session.cs App.cs AppProcesses.cs EndApp.cs RoutePanel.cs Runtime.cs Subscriptions.cs Library.cs Import.cs ShareLinks.cs OutboundImport.cs About.cs ReleaseClient.cs UpdateFiles.cs OnlineUpdate.cs $versionFile "$obj\Payload.cs"
    if ($LASTEXITCODE) { throw "启动器编译失败 ($LASTEXITCODE)" }
} finally { Pop-Location }

$portable = "$dist\Yanxian-$version-Portable-x64.exe"
Copy-Item -LiteralPath $exe -Destination $portable -Force
Write-Host "$portable  SHA256 $(Digest $portable)"
if (!$PortableOnly) {
    $setup = "$dist\Yanxian-$version-Setup-x64.exe"
    & "$PSScriptRoot\setup\src\build.ps1" -InputExe $portable -Icon $icon -OutputExe $setup
    if ($LASTEXITCODE -or !(Test-Path -LiteralPath $setup)) { throw '安装器编译失败。' }
    Write-Host "$setup  SHA256 $(Digest $setup)"
}
