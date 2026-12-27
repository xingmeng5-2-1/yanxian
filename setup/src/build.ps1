param(
    [string]$InputExe = (Join-Path $PSScriptRoot '..\..\build\obj\沿线启动器.exe'),
    [string]$Icon = (Join-Path $PSScriptRoot '..\..\build\obj\Line.ico'),
    [string]$OutputExe
)
$ErrorActionPreference = 'Stop'
$launcher = (Get-Item -LiteralPath $InputExe).FullName
$logo = (Get-Item -LiteralPath $Icon).FullName
$identity = [Reflection.AssemblyName]::GetAssemblyName($launcher)
if ($identity.Name -cne '沿线启动器' -or $identity.Version.Revision -ne 0) {
    throw 'Expected the Yanxian launcher with a three-part release version.'
}
$version = $identity.Version.ToString(4)
if (!$OutputExe) {
    $OutputExe = Join-Path $PSScriptRoot "..\build\Yanxian-$($identity.Version.ToString(3))-Setup-x64.exe"
}
$result = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputExe)
if ($result -eq $launcher -or [IO.Path]::GetExtension($result) -ne '.exe') {
    throw 'Choose a separate .exe for the setup output.'
}
$vswhere = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio\Installer\vswhere.exe'
$vs = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath
if (!$vs) { throw 'Install Visual Studio Build Tools with MSBuild and .NET desktop tools.' }
$csc = Join-Path $vs 'MSBuild\Current\Bin\Roslyn\csc.exe'
if (!(Test-Path -LiteralPath $csc)) { throw 'Roslyn compiler not found.' }
$fx = "$env:windir\Microsoft.NET\Framework64\v4.0.30319"
$wpf = @("/r:$fx\WPF\PresentationCore.dll", "/r:$fx\WPF\PresentationFramework.dll", "/r:$fx\WPF\WindowsBase.dll", "/r:$fx\System.Xaml.dll")
$directory = [IO.Path]::GetDirectoryName($result)
$null = [IO.Directory]::CreateDirectory($directory)
$obj = Join-Path $directory ('.pack-' + [guid]::NewGuid().ToString('N'))
$null = [IO.Directory]::CreateDirectory($obj)
Push-Location -LiteralPath $obj
try {
    Copy-Item -LiteralPath $launcher -Destination 'Launcher.bin'
    Copy-Item -LiteralPath $logo -Destination 'Line.ico'
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Setup.xaml') -Destination 'Setup.xaml'
    $manifest = [xml][IO.File]::ReadAllText("$PSScriptRoot\setup.manifest")
    $manifest.assembly.assemblyIdentity.version = $version
    $manifest.Save("$obj\setup.manifest")
    [IO.File]::WriteAllText("$obj\Version.cs", '[assembly:System.Reflection.AssemblyVersion("'+$version+'")]')
    $sha = (Get-FileHash -LiteralPath 'Launcher.bin' -Algorithm SHA256).Hash
    [IO.File]::WriteAllText((Join-Path $obj 'SHA256.txt'), $sha, [Text.Encoding]::ASCII)
    Write-Host "Launcher SHA256: $sha"
    $options = @(
        '/nologo', '/target:winexe', '/platform:x64', '/deterministic+', '/optimize+',
        '/utf8output', '/codepage:65001', '/langversion:latest',
        '/r:System.dll', '/r:System.Core.dll', '/r:System.Xml.dll',
        '/win32icon:Line.ico', '/win32manifest:setup.manifest', 'Version.cs',
        '/resource:Launcher.bin,Yanxian.exe', '/resource:SHA256.txt,SHA256.txt',
        '/resource:Line.ico,Line.ico', '/resource:Setup.xaml,Setup.xaml',
        "/out:$result", "$PSScriptRoot\Installer.cs", "$PSScriptRoot\Setup.cs", "$PSScriptRoot\Shell.cs"
    )
    & $csc @wpf @options
    if ($LASTEXITCODE -ne 0) { throw "Setup compilation failed ($LASTEXITCODE)." }
    Get-FileHash -LiteralPath $result -Algorithm SHA256
} finally {
    Pop-Location
    foreach ($name in 'Launcher.bin','Line.ico','Setup.xaml','SHA256.txt','setup.manifest','Version.cs') {
        $file = Join-Path $obj $name
        if ([IO.File]::Exists($file)) { [IO.File]::Delete($file) }
    }
    [IO.Directory]::Delete($obj, $false)
}
