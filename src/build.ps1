param([switch]$EngineOnly,[switch]$SkipEngine,[switch]$UiOnly)
$ErrorActionPreference='Stop'
Set-Location -LiteralPath $PSScriptRoot
$vsw=Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$vs=& $vsw -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if(!$vs){throw 'Visual Studio Build Tools (x64 C++ and .NET desktop) required'}
$vc=(Get-ChildItem -LiteralPath "$vs\VC\Tools\MSVC" -Directory|Sort-Object Name -Descending |Select-Object -First 1).FullName
$sdk=Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10'
$ver=(Get-ChildItem -LiteralPath "$sdk\Lib" -Directory|Sort-Object Name -Descending |Select-Object -First 1).Name
$env:INCLUDE="$vc\include;$sdk\Include\$ver\ucrt;$sdk\Include\$ver\shared;$sdk\Include\$ver\um"
$env:LIB="$vc\lib\x64;$sdk\Lib\$ver\ucrt\x64;$sdk\Lib\$ver\um\x64"
$cl="$vc\bin\Hostx64\x64\cl.exe"
$csc="$vs\MSBuild\Current\Bin\Roslyn\csc.exe"
$fx="$env:windir\Microsoft.NET\Framework64\v4.0.30319"
$base=(New-Item -ItemType Directory -Path ..\build -Force).FullName
$app=(New-Item -ItemType Directory -Path "$base\Line" -Force).FullName
$run=(New-Item -ItemType Directory -Path "$app\runtime" -Force).FullName
$obj=(New-Item -ItemType Directory -Path "$base\obj" -Force).FullName
$enc=[Text.UTF8Encoding]::new($false)
function sha($p){return (Get-FileHash -LiteralPath $p -Algorithm SHA256).Hash}
if((sha 'driver\WinDivert.dll') -ne 'C1E060EE19444A259B2162F8AF0F3FE8C4428A1C6F694DCE20DE194AC8D7D9A2' -or (sha 'driver\WinDivert64.sys') -ne '8DA085332782708D8767BCACE5327A6EC7283C17CFB85E40B03CD2323A90DDC2'){throw 'Unexpected WinDivert build. Check the source before changing the manifest.'}
if(!$SkipEngine -and !$UiOnly){
 if((sha 'upstream\ProxyBridge.c') -ne '923393896FFBA01CF1A1653C4F9C1C027C1362599CE1BB0A4B715566BB731770'){throw 'upstream hash changed'}
 $raw=[IO.File]::ReadAllText("$PSScriptRoot\upstream\ProxyBridge.c")
 $raw=[regex]::Replace($raw,'(?s)// Windows Firewall rule for the relay\..*?(?=PROXYBRIDGE_API BOOL ProxyBridge_Start\()',"// Local build: never write Windows Firewall settings." + [Environment]::NewLine)
 $raw=[regex]::Replace($raw,'(?m)^    g_fw_thread = CreateThread[^\r\n]+','')
 $raw=[regex]::Replace($raw,'(?s)    if \(g_fw_thread != NULL\).*?(?=    // Close every live relay)','')
 if($raw -match 'fw_ensure_thread|netsh.exe|g_fw_thread' -or $raw -notmatch 'BOOL ProxyBridge_Start\('){throw 'Source mismatch'}
 # No process/DNS lookups are needed for a stats-only, logging-disabled build.
 $marker='if (n < max) n += udp_flows_snapshot(out + n, max - n);'
 if(!$raw.Contains($marker)){throw 'Unexpected statistics API'}
 $raw=$raw.Replace($marker,$marker+[Environment]::NewLine+'    if (!g_traffic_logging_enabled) return n;')
 # Do not redirect an existing, untracked connection halfway through its TCP session.
 $raw=[regex]::Replace($raw,'(?s)(// Teardown of an untracked flow:.*?|// Teardown of a flow we are not tracking:.*?)if \(tcp_header->Fin \|\| tcp_header->Rst\)', '$1if (!tcp_header->Syn || tcp_header->Ack || tcp_header->Fin || tcp_header->Rst)')
 if(([regex]::Matches($raw,'if \(!tcp_header->Syn \|\| tcp_header->Ack \|\| tcp_header->Fin')).Count -ne 2){throw 'TCP guard mismatch'}
 [IO.File]::WriteAllText("$obj\ProxyBridge.c",$raw,$enc)
 Copy-Item -Path .\driver\WinDivert.dll,.\driver\WinDivert64.sys -Destination $run -Force
 $mods=@(Get-ChildItem -Path 'upstream\pb_*.c' |ForEach-Object {$_.FullName})
 & $cl /nologo /utf-8 /O2 /MT /W3 /GS /guard:cf /D_WIN32_WINNT=0x0601 /DNDEBUG /DPROXYBRIDGE_EXPORTS /Iupstream /Idriver /LD "/Fo$obj\\" "$obj\ProxyBridge.c" @mods /link /GUARD:CF /OPT:REF /RELEASE /DYNAMICBASE /NXCOMPAT "/IMPLIB:$obj\LocalRoute.lib" "/OUT:$run\LocalRoute.dll" driver\WinDivert.lib ws2_32.lib iphlpapi.lib advapi32.lib
 if($LASTEXITCODE){throw 'Engine build failed'}
}
if($EngineOnly){exit 0}
$common=@('/nologo','/platform:x64','/optimize+','/utf8output','/codepage:65001','/langversion:latest','/r:System.dll','/r:System.Core.dll','/r:System.Xml.dll','/r:System.Security.dll','/r:System.Drawing.dll')
$wpf=@("/r:$fx\WPF\PresentationCore.dll","/r:$fx\WPF\PresentationFramework.dll","/r:$fx\WPF\WindowsBase.dll","/r:$fx\System.Xaml.dll")
$manifest='internal static class Pinned { public const string Core="'+(sha "$run\LocalRoute.dll")+'", Library="'+(sha "$run\WinDivert.dll")+'", Driver="'+(sha "$run\WinDivert64.sys")+'"; }'
[IO.File]::WriteAllText("$obj\Digests.cs",$manifest,$enc)
if(!$UiOnly){
 & $csc @common /target:winexe /win32manifest:relay.manifest "/out:$run\RouteAgent.exe" Shared.cs Agent.cs "$obj\Digests.cs"
 if($LASTEXITCODE){throw 'Agent build failed'}
}
[IO.File]::WriteAllText("$obj\Host.cs",'internal static class PinnedHost { public const string Hash="'+(sha "$run\RouteAgent.exe")+'"; }',$enc)
& $csc @common @wpf /target:winexe /define:ALONG_DESKTOP /win32manifest:app.manifest /win32icon:Line.ico "/out:$app\沿线启动器.exe" /resource:Main.xaml,Main.xaml /resource:Line.ico,Line.ico Shared.cs Session.cs App.cs AppProcesses.cs EndApp.cs "$obj\Host.cs"
if($LASTEXITCODE){throw 'Launcher build failed'}
Copy-Item .\upstream\LICENSE "$run\ProxyBridge-LICENSE.txt"
Copy-Item .\driver\LICENSE "$run\WinDivert-LICENSE.txt"
"Build ready: $app" 
