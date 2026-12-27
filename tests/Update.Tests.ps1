#Requires -Version 7.0
# Run after build.ps1 on Windows. Never start the real launcher, relay, or installer.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$vswhere = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio\Installer\vswhere.exe'
$vs = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath
$csc = "$vs\MSBuild\Current\Bin\Roslyn\csc.exe"
$fx = "$env:windir\Microsoft.NET\Framework64\v4.0.30319"
$dir = Join-Path $root ("build\更新测试 " + [guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $dir
Push-Location $dir
try {
    $v = [version](Get-Content "$root\VERSION" -Raw).Trim()
    $next = [version]::new($v.Major, $v.Minor, ($v.Build+1), 0)
    $exe = '沿线启动器.exe'
    $opt = @('/nologo','/platform:x64','/codepage:65001','/langversion:latest',"/out:$exe","$root\src\UpdateFiles.cs")
    $source = @'
using System.IO;
[assembly: System.Reflection.AssemblyVersion("NEXT")]
class NewApp {
    static void Main(string[] args) {
        if (File.Exists("exit-before-ready")) return;
        File.WriteAllText("started", "ok");
        UpdateFiles.NotifyReady(args);
    }
}
'@
    Set-Content Next.cs $source.Replace("NEXT",$next.ToString()) -Encoding utf8NoBOM
    & $csc @opt /target:winexe Next.cs
    if ($LASTEXITCODE) { throw 'New fixture build failed' }
    Rename-Item -LiteralPath $exe -NewName 'next.exe'
    Copy-Item "$root\build\runtime\Yanxian.Update.exe" .
    & $csc @opt /target:exe /main:Fixture "/r:$fx\WPF\PresentationFramework.dll" "/r:$fx\WPF\WindowsBase.dll" "/r:$fx\WPF\PresentationCore.dll" "$root\src\OnlineUpdate.cs" "$root\src\UpdateWorker.cs" "$root\build\obj\Version.cs" "$root\build\obj\Payload.cs" "$PSScriptRoot\UpdateFixture.cs"
    if ($LASTEXITCODE) { throw 'Old fixture build failed' }
    Rename-Item -LiteralPath $exe -NewName '沿线 测试.exe'
    $target = Join-Path $dir '沿线 测试.exe'
    $old = (Get-FileHash $target).Hash
    $expected = (Get-FileHash 'next.exe').Hash
    foreach ($case in 'version','digest','cancel','decline','rollback','apply') {
        & $target $case
        if ($LASTEXITCODE) { throw "$case failed: $LASTEXITCODE" }
        if ($case -eq 'rollback') { Remove-Item -LiteralPath (Join-Path $dir 'exit-before-ready') }
        if ($case -eq 'apply') {
            for ($i=0; $i -lt 150 -and (!(Test-Path started) -or (Get-ChildItem '.yanxian-*')); $i++) {
                Start-Sleep -Milliseconds 100
            }
            if (!(Test-Path started) -or (Get-FileHash $target).Hash -ne $expected) { throw 'Handoff failed' }
        } elseif ((Get-FileHash $target).Hash -ne $old) { throw 'Changed existing launcher' }
        if (Get-ChildItem '.yanxian-*') { throw 'Unexpected temporary files' }
        "PASS $case"
    }
} finally { Pop-Location }
