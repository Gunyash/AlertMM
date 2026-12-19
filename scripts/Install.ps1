[CmdletBinding()]
param([switch] $VerifyOnly)

$ErrorActionPreference = 'Stop'
$packagePath = Join-Path $PSScriptRoot 'AlertMM.msix'
$certificatePath = Join-Path $PSScriptRoot 'AlertMM.cer'
$release = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'release.json') -Raw | ConvertFrom-Json
$certificateBytes = [IO.File]::ReadAllBytes($certificatePath)
$sha256 = [Security.Cryptography.SHA256]::Create()
try { $certificateHash = [BitConverter]::ToString($sha256.ComputeHash($certificateBytes)).Replace('-', '') }
finally { $sha256.Dispose() }

if ($certificateHash -ne $release.CertificateSha256 -or
    (Get-FileHash -LiteralPath $packagePath -Algorithm SHA256).Hash -ne $release.PackageSha256) {
    throw 'The release files are incomplete or were changed. Get a fresh copy of the archive from the sender.'
}

if ([Security.Cryptography.X509Certificates.X509Certificate2]::GetCertContentType($certificateBytes) -ne 'Cert') {
    throw 'Expected a public X.509 certificate.'
}
$certificate = [Security.Cryptography.X509Certificates.X509Certificate2]::new($certificateBytes)
if ($certificate.Subject -cne 'CN=AlertMM' -or (Get-Date) -lt $certificate.NotBefore -or (Get-Date) -ge $certificate.NotAfter) {
    throw 'The AlertMM publisher certificate is invalid or expired.'
}

Add-Type -AssemblyName System.IO.Compression.FileSystem
Add-Type -AssemblyName System.Security
$archive = [IO.Compression.ZipFile]::OpenRead($packagePath)
try {
    $signature = $archive.GetEntry('AppxSignature.p7x')
    if ($null -eq $signature -or $signature.Length -lt 5 -or $signature.Length -gt 1MB) {
        throw 'The MSIX has no supported signature.'
    }
    $reader = [IO.BinaryReader]::new($signature.Open())
    try {
        if ([Text.Encoding]::ASCII.GetString($reader.ReadBytes(4)) -cne 'PKCX') { throw 'Invalid MSIX signature format.' }
        $cms = [Security.Cryptography.Pkcs.SignedCms]::new()
        $cms.Decode($reader.ReadBytes([int] ($signature.Length - 4)))
    } finally {
        $reader.Dispose()
    }
} finally {
    $archive.Dispose()
}

$cms.CheckSignature($true)
if ($cms.SignerInfos.Count -ne 1 -or $cms.SignerInfos[0].Certificate.Thumbprint -ne $certificate.Thumbprint) {
    throw 'The included certificate is not the MSIX signer.'
}
Write-Host "Verified AlertMM $($release.Version). Publisher certificate SHA-256: $certificateHash"
if ($VerifyOnly) { return }

if ([Environment]::OSVersion.Version.Build -lt 19041 -or $env:PROCESSOR_ARCHITECTURE -ne 'AMD64') {
    throw 'This build requires 64-bit x64 Windows 10 version 2004 or Windows 11. Open Install.cmd in x64 Windows.'
}

$trustedPath = 'Cert:\LocalMachine\TrustedPeople\' + $certificate.Thumbprint
if (-not (Test-Path -LiteralPath $trustedPath)) {
    Write-Host 'The first installation needs administrator approval to trust this publisher on this computer.'
    Write-Host 'Continue only if you received this archive from a sender you trust.'

    # Pass the verified DER bytes, so the elevated process never reopens a user-writable file.
    $der = [Convert]::ToBase64String($certificateBytes)
    $trust = '$ErrorActionPreference=''Stop''; $cert=[Security.Cryptography.X509Certificates.X509Certificate2]::new([Convert]::FromBase64String(''{0}'')); $store=[Security.Cryptography.X509Certificates.X509Store]::new(''TrustedPeople'',''LocalMachine''); try {{ $store.Open(''ReadWrite''); $store.Add($cert) }} finally {{ $store.Dispose(); $cert.Dispose() }}' -f $der
    $arguments = '-NoLogo -NoProfile -NonInteractive -Command "{0}"' -f $trust
    $windowsPowerShell = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
    $process = Start-Process -FilePath $windowsPowerShell -ArgumentList $arguments -Verb RunAs -WindowStyle Hidden -Wait -PassThru
    if ($process.ExitCode -ne 0 -or -not (Test-Path -LiteralPath $trustedPath)) {
        throw 'Windows did not trust the publisher certificate. Ask an administrator to approve the first installation.'
    }
}

# Windows also checks the signed MSIX block map during installation.
if ((Get-FileHash -LiteralPath $packagePath -Algorithm SHA256).Hash -ne $release.PackageSha256) {
    throw 'The package changed during installation.'
}
try {
    Add-AppxPackage -Path $packagePath
} catch {
    if ($_.ToString() -match '0x80073D02') { Write-Host 'Close AlertMM and run Install.cmd again.' }
    if ($_.ToString() -match '0x80073CFB') { Write-Host 'A different build is already registered. Back up the working config before removing an old development build.' }
    throw
}
Write-Host 'AlertMM is installed. Open AlertMM from the Start menu.'
