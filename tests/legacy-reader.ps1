$ErrorActionPreference = 'Stop'
$projectPath = Split-Path -Parent $PSScriptRoot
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
$target = Join-Path ([IO.Path]::GetTempPath()) ('LegacyReaderCheck-' + [Guid]::NewGuid() + '.exe')
$libs = 'mscorlib','System','System.Core','System.Windows.Forms','System.Drawing','System.IO.Compression','System.IO.Compression.FileSystem','System.Xml','System.Xml.Linq','System.Web.Extensions','WindowsBase','System.Xaml','PresentationCore','PresentationFramework'
$refs = foreach ($lib in $libs) {
    $dll = Join-Path $frameworkRef ($lib + '.dll')
    if (-not (Test-Path -LiteralPath $dll)) { $dll = Join-Path $frameworkRef ("WPF\$lib.dll") }
    '/r:' + $dll
}
$sources = @((Get-ChildItem -LiteralPath (Join-Path $projectPath 'src') -Filter '*.cs').FullName) + (Join-Path $PSScriptRoot 'LegacyReaderCheck.cs')
try {
    & dotnet $compiler /nologo /nostdlib+ /target:exe /main:LegacyReaderCheck /langversion:latest /utf8output "/out:$target" $refs $sources
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    & $target @args
    exit $LASTEXITCODE
} finally {
    if(Test-Path -LiteralPath $target) { Remove-Item -LiteralPath $target }
}
