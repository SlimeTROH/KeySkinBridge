# Windows maintainer tool. Only local file writes, no publish and no automatic tag.
[CmdletBinding()]
param([string]$Exe,[string]$Output,[string]$Notes,[string[]]$Previous,
      [string]$Pages,[string]$PrivatePath=(Join-Path $env:LOCALAPPDATA 'KeySkinBridge\Signing\stable.dpapi'),
      [string]$PublicPath)
$ErrorActionPreference='Stop'
$root=(Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..')).Path
if(!$PublicPath){$PublicPath=Join-Path $root 'src\UpdateKey.txt'}
if(!$Exe){$Exe=Join-Path $root 'outputs\MalodyKeyBridge.exe'}
$Exe=(Resolve-Path -LiteralPath $Exe).Path
$version=([Version](Get-Item -LiteralPath $Exe).VersionInfo.FileVersion).ToString(3)
if(!$Output){$Output=Join-Path $root "outputs\updates\v$version"}
if(!$Notes){$Notes=Join-Path $root "docs\release-$version.md"}
if(!(Test-Path -LiteralPath $Notes)){throw "Release notes not found: $Notes"}
if(!$Pages){$Pages=$env:KSB_PAGES_HOST}
if(!$Pages -and (Test-Path -LiteralPath "$env:LOCALAPPDATA\KeySkinBridge\Signing\pages.txt")){
    $Pages=(Get-Content -LiteralPath "$env:LOCALAPPDATA\KeySkinBridge\Signing\pages.txt" -Raw).Trim()
}
if(!$Pages){$Pages='-'}
$work=New-Item -Path (Join-Path $root 'work\pack-updates') -ItemType Directory -Force
if(!$PSBoundParameters.ContainsKey('Previous')){
    $repo='SlimeTROH/KeySkinBridge'
    $data=gh api "repos/$repo/releases?per_page=30" | ConvertFrom-Json
    if($LASTEXITCODE){throw 'GitHub releases unavailable. Provide -Previous explicitly.'}
    $Previous=@()
    foreach($release in $data){
        if($release.draft -or $release.prerelease -or $release.tag_name -notmatch '^v\d+\.\d+\.\d+$' -or [version]$release.tag_name.Substring(1) -ge [version]$version){continue}
        $asset=$release.assets|Where-Object name -eq MalodyKeyBridge.exe|Select-Object -First 1
        if(!$asset){continue}
        $dest=Join-Path $work.FullName $release.tag_name
        gh release download $release.tag_name --repo $repo -p MalodyKeyBridge.exe --dir $dest --clobber
        if($LASTEXITCODE){throw 'Failed to fetch a base release.'}
        $base=Join-Path $dest MalodyKeyBridge.exe
        if($asset.digest -and ('sha256:'+(Get-FileHash -LiteralPath $base).Hash) -ne $asset.digest){throw 'Base hash mismatch'}
        $Previous+=$base
        if($Previous.Count -eq 3){break}
    }
}
$compiler = Get-ChildItem (Join-Path $env:ProgramFiles 'dotnet\sdk') -Directory |
    Sort-Object { [version](($_.Name -split '-')[0]) } -Descending |
    ForEach-Object { Join-Path $_.FullName 'Roslyn\bincore\csc.dll' } | Where-Object {Test-Path $_} | Select-Object -First 1
$refs=@('mscorlib','System','System.Core','System.IO.Compression','System.Web.Extensions','System.Security') |
    ForEach-Object { '/r:'+(Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319\$_.dll") }
$pack=Join-Path $work.FullName Pack.exe
& dotnet $compiler /nologo /nostdlib+ /optimize+ /define:UPDATE_PACKAGER /langversion:latest /target:exe "/out:$pack" $refs (Join-Path $root 'src\UpdatePackage.cs') (Join-Path $PSScriptRoot 'Pack.cs')
if($LASTEXITCODE){throw 'Packager compilation failed'}
if((Test-Path -LiteralPath $Output) -and (Get-ChildItem -LiteralPath $Output -Force|Select-Object -First 1)){throw 'Output must be a fresh directory. Reuse already signed files for retries.'}
& $pack $Exe $Output $Notes $PublicPath $PrivatePath $Pages @Previous
if($LASTEXITCODE){throw 'Signing or package verification failed'}
Write-Output "Local signed artifacts: $Output"
