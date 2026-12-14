param([switch]$DesktopCheck)
$ErrorActionPreference = 'Stop'
$projectPath = $PSScriptRoot
$frameworkRef = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Reference Assemblies\Microsoft\Framework\.NETFramework\v4.7.2'
if (-not (Test-Path -LiteralPath $frameworkRef)) {
    $frameworkRef = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
}
$sdkPath = Join-Path $env:ProgramFiles 'dotnet\sdk'
$compiler = Get-ChildItem -LiteralPath $sdkPath -Directory |
    Sort-Object { [version](($_.Name -split '-')[0]) } -Descending |
    ForEach-Object { Join-Path $_.FullName 'Roslyn\bincore\csc.dll' } |
    Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
if (-not $compiler) { throw 'Install a .NET SDK to build this project.' }
$out = New-Item -ItemType Directory -Force -Path (Join-Path $projectPath 'outputs')
$target = Join-Path $out.FullName 'MalodyKeyBridge.exe'
$libs = 'mscorlib','System','System.Core','System.Windows.Forms','System.Drawing','System.IO.Compression','System.IO.Compression.FileSystem','System.Xml','System.Xml.Linq','System.Web.Extensions','WindowsBase','System.Xaml','PresentationCore','PresentationFramework'
$refs = foreach ($lib in $libs) {
    $dll = Join-Path $frameworkRef ($lib + '.dll')
    if (-not (Test-Path -LiteralPath $dll)) { $dll = Join-Path $frameworkRef ("WPF\$lib.dll") }
    '/r:' + $dll
}
$sources = (Get-ChildItem -LiteralPath (Join-Path $projectPath 'src') -Filter '*.cs').FullName
$resources = (Get-ChildItem -LiteralPath (Join-Path $projectPath 'src') | Where-Object { $_.Extension -in '.lua','.txt','.xaml','.zip' }) | ForEach-Object { '/resource:' + $_.FullName + ',' + $_.Name }
$kind = @('/target:winexe')
if ($DesktopCheck) {
    $workDir = New-Item -ItemType Directory -Force -Path (Join-Path $projectPath 'work')
    $target = Join-Path $workDir.FullName 'DesktopCheck.exe'
    $kind = @('/target:exe','/main:DesktopCheck')
    $sources += Join-Path $projectPath 'tests\DesktopCheck.cs'
}
& dotnet $compiler /nologo /nostdlib+ @kind /platform:anycpu /langversion:latest /optimize+ /deterministic+ /utf8output $resources "/out:$target" $refs $sources
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
$built = Get-Item -LiteralPath $target
if (-not $DesktopCheck) {
    $version = ([Version]$built.VersionInfo.FileVersion).ToString(3)
    $versioned = Join-Path $out.FullName ("MalodyKeyBridge-" + $version + "-皮肤双向转换器.exe")
    Copy-Item -LiteralPath $target -Destination $versioned -Force -ErrorAction Stop
}
$built | Select-Object FullName,Length
