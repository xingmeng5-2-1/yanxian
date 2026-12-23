$ErrorActionPreference='Stop'
$homeDir=$PSScriptRoot
$dest=(New-Item -ItemType Directory -Force -Path (Join-Path $homeDir '..\build')).FullName
$vsw=Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$vs=& $vsw -latest -products '*' -property installationPath
$csc="$vs\MSBuild\Current\Bin\Roslyn\csc.exe"
if(!(Test-Path -LiteralPath $csc)){throw 'Roslyn and .NET Framework 4.8 desktop required'}
$fx="$env:windir\Microsoft.NET\Framework64\v4.0.30319"
$wpf=@("/r:$fx\WPF\PresentationCore.dll","/r:$fx\WPF\PresentationFramework.dll","/r:$fx\WPF\WindowsBase.dll","/r:$fx\System.Xaml.dll")
Push-Location -LiteralPath $homeDir
try {
 if((Get-FileHash -LiteralPath '.\沿线启动器-1.4.zip').Hash -ne '9C027576BF2771861C81B0EF84F41B6CAB8B2D767AE90228B1DF7B338A9C0FD6'){throw 'Wrong 1.4 release payload'}
 $exe="$dest\沿线安装程序.exe"
 & $csc @wpf /nologo /utf8output /codepage:65001 /target:winexe /langversion:latest /platform:x64 /optimize+ /deterministic+ /win32manifest:setup.manifest /win32icon:Line.ico "/out:$exe" /r:System.dll /r:System.Core.dll /r:System.Xml.dll /r:System.IO.Compression.dll /r:Microsoft.CSharp.dll /r:System.Windows.Forms.dll /resource:沿线启动器-1.4.zip,Line.zip /resource:payload.sha256,Files.sha256 /resource:legacy.sha256,Legacy.sha256 /resource:Line.ico,Line.ico /resource:Setup.xaml,Setup.xaml Installer.cs Setup.cs Shell.cs
 if($LASTEXITCODE){throw "Setup build rc=$LASTEXITCODE"}
 "Build rc=0, bytes=$((Get-Item $exe).Length), SHA256=$((Get-FileHash $exe).Hash)"
}finally{Pop-Location}
