# Run once on the maintainer's Windows account. Never replace a published trust anchor.
[CmdletBinding()]
param([string]$PublicPath,
      [string]$PrivatePath = (Join-Path $env:LOCALAPPDATA 'KeySkinBridge\Signing\stable.dpapi'))
$ErrorActionPreference='Stop'
if(!$PublicPath){$PublicPath=Join-Path $PSScriptRoot '..\..\src\UpdateKey.txt'}
Add-Type -AssemblyName System.Security
if ((Test-Path -LiteralPath $PublicPath) -and !(Test-Path -LiteralPath $PrivatePath)) {
    throw 'This checkout already trusts a release key. Restore your signing key from backup. A fork must explicitly choose new output paths.'
}
$cp=New-Object System.Security.Cryptography.CspParameters(24)
$cp.Flags=[Security.Cryptography.CspProviderFlags]::CreateEphemeralKey
$rsa=New-Object System.Security.Cryptography.RSACryptoServiceProvider(3072,$cp)
try {
    if(Test-Path -LiteralPath $PrivatePath) {
        $raw=[Security.Cryptography.ProtectedData]::Unprotect([IO.File]::ReadAllBytes($PrivatePath),$null,'CurrentUser')
        $rsa.ImportCspBlob($raw)
    } else {
        $null=New-Item -Path (Split-Path -Parent $PrivatePath) -ItemType Directory -Force
        $raw=$rsa.ExportCspBlob($true)
        $encrypted=[Security.Cryptography.ProtectedData]::Protect($raw,$null,'CurrentUser')
        $file=[IO.File]::Open($PrivatePath,'CreateNew','Write','None')
        try { $file.Write($encrypted,0,$encrypted.Length) } finally { $file.Dispose() }
    }
    $pub=$rsa.ToXmlString($false)
    if(Test-Path -LiteralPath $PublicPath) {
        if([IO.File]::ReadAllText($PublicPath).Trim() -cne $pub) { throw 'Key mismatch. No changes made.' }
    } else { [IO.File]::WriteAllText($PublicPath,$pub,[Text.Encoding]::ASCII) }
    Write-Output "Signing key ready (Windows DPAPI, current user). Public key: $PublicPath"
} finally {
    if($raw){ [Array]::Clear($raw,0,$raw.Length) }
    $rsa.Dispose()
}
