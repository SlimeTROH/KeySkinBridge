# Run with Windows PowerShell or pwsh. Uses disposable local keys and never publishes.
$ErrorActionPreference='Stop'
$root=(Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$dir=(New-Item -Path (Join-Path $root ("work\updates-test-"+[Guid]::NewGuid().ToString("N"))) -ItemType Directory).FullName
$oldRoot=$env:KSB_TEST
$oldFlag=$env:KSB_ROLLBACK
try {
    $env:KSB_TEST=$dir
    $pub=Join-Path $dir 'UpdateKey.txt'
    $secret=Join-Path $dir 'test.dpapi'
    & (Join-Path $root 'tools\updates\Initialize-Key.ps1') -PublicPath $pub -PrivatePath $secret
    $csc=Get-ChildItem "$env:ProgramFiles\dotnet\sdk" -Directory|Sort-Object Name -Descending|ForEach-Object {Join-Path $_.FullName 'Roslyn\bincore\csc.dll'}|Where-Object {Test-Path $_}|Select-Object -First 1
    $ref=@('mscorlib','System','System.Core','System.IO.Compression','System.Web.Extensions','System.Security')|ForEach-Object {'/r:'+(Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319\$_.dll")}
    $source=@('UpdateInstall','UpdatePackage','UpdateClient')|ForEach-Object {
        $s=[IO.File]::ReadAllText((Join-Path $root "src\$_.cs"))
        $s=$s.Replace('Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)','Environment.GetEnvironmentVariable("KSB_TEST")').Replace('System.Windows.MessageBox.Show("更新未完成。\n"+ex.Message,"KeySkinBridge");','File.WriteAllText(Path.Combine(UpdateSettings.Home,"install-error.txt"),ex.Message);')
        $file=Join-Path $dir "$_.cs";[IO.File]::WriteAllText($file,$s);$file
    }
    $base=Join-Path $dir 'old'
    $next=Join-Path $dir 'new'
    foreach($d in $base,$next){
        $null=New-Item -ItemType Directory -Path $d
        $define=if($d -eq $base){'OLD_BINARY'}else{'NEW_BINARY'}
        & dotnet $csc /nologo /nostdlib+ /deterministic+ /utf8output /langversion:latest /target:exe "/out:$d\MalodyKeyBridge.exe" "/define:$define" "/resource:$pub,UpdateKey.txt" $ref $source (Join-Path $root 'tests\UpdateCheck.cs')
        if($LASTEXITCODE){throw 'Test build failed'}
    }
    $bundle=Join-Path $dir 'bundle'
    & (Join-Path $root 'tools\updates\New-Update.ps1') -Exe "$next\MalodyKeyBridge.exe" -Previous @("$base\MalodyKeyBridge.exe") -Output $bundle -Notes (Join-Path $root 'docs\release-2.1.16.md') -PrivatePath $secret -PublicPath $pub -Pages 'ksb-test.pages.dev'
    foreach($mode in 'success','failure'){
        $dest=Join-Path $dir ("桥 接器 (新) "+$mode+".exe")
        Copy-Item -LiteralPath "$base\MalodyKeyBridge.exe" -Destination $dest
        $env:KSB_ROLLBACK=if($mode -eq 'failure'){'1'}else{'0'}
        & $dest
        if($LASTEXITCODE){throw "Updater failed $LASTEXITCODE"}
        $marker=if($mode -eq 'success'){"$dir\started.txt"}else{"$dir\KeySkinBridge\install-error.txt"}
        for($attempt=0;$attempt -lt 100 -and !(Test-Path -LiteralPath $marker);$attempt++){Start-Sleep -Milliseconds 150}
        if(!(Test-Path -LiteralPath $marker)){throw "No result at $marker"}
        $expected=if($mode -eq 'success'){$next}else{$base}
        if ((Get-FileHash -LiteralPath $dest).Hash -ne (Get-FileHash -LiteralPath "$expected\MalodyKeyBridge.exe").Hash){throw "Wrong executable after $mode"}
        Write-Output "Rename + process handoff + $mode verification OK"
    }
}finally{$env:KSB_TEST=$oldRoot;$env:KSB_ROLLBACK=$oldFlag}
