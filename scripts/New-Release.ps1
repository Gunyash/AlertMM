[CmdletBinding()]
param(
    [string] $PackagePath,
    [string] $CertificateThumbprint,
    [switch] $CreateSigningCertificate
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$appDirectory = Join-Path $root 'AlertMM'
$project = Join-Path $appDirectory 'AlertMM.csproj'
$packagesDirectory = Join-Path $appDirectory 'AppPackages'
[xml] $manifest = Get-Content -LiteralPath (Join-Path $appDirectory 'Package.appxmanifest') -Raw
$identity = $manifest.Package.Identity
$releaseBase = 'AlertMM-{0}-x64' -f $identity.Version
$releasePath = Join-Path $packagesDirectory "$releaseBase.zip"
if (Test-Path -LiteralPath $releasePath) {
    throw "A release for version $($identity.Version) already exists. Increase the version in Package.appxmanifest before publishing a new build."
}

& dotnet run --project (Join-Path $root 'tests\AlertMM.Checks.csproj') -c Release
if ($LASTEXITCODE -ne 0) { throw 'AlertMM checks failed.' }

if (-not $PackagePath) {
    & dotnet build $project -c Release -p:Platform=x64 -p:GenerateAppxPackageOnBuild=true -p:DebugType=None -p:DebugSymbols=false --no-incremental "-p:PathMap=$root=/_/AlertMM"
    if ($LASTEXITCODE -ne 0) { throw 'The MSIX build failed.' }

    $packageBase = 'AlertMM_{0}_x64' -f $identity.Version
    $PackagePath = Join-Path $packagesDirectory "${packageBase}_Test\${packageBase}.msix"
}
$PackagePath = (Get-Item -LiteralPath $PackagePath).FullName

Add-Type -AssemblyName System.IO.Compression.FileSystem
$archive = [IO.Compression.ZipFile]::OpenRead($PackagePath)
try {
    $entry = $archive.GetEntry('AppxManifest.xml')
    if ($null -eq $entry -or $null -ne $archive.GetEntry('AppxSignature.p7x')) {
        throw 'Supply an unsigned AlertMM MSIX.'
    }
    $reader = [IO.StreamReader]::new($entry.Open())
    try { [xml] $packageManifest = $reader.ReadToEnd() }
    finally { $reader.Dispose() }
} finally {
    $archive.Dispose()
}

$packageIdentity = $packageManifest.Package.Identity
if ($packageIdentity.Name -cne $identity.Name -or $packageIdentity.Publisher -cne $identity.Publisher -or
    $packageIdentity.Version -cne $identity.Version -or $packageIdentity.ProcessorArchitecture -cne 'x64') {
    throw 'The package does not match this project identity, version and x64 architecture.'
}
if ($packageManifest.Package.Dependencies.PackageDependency) {
    throw 'The MSIX has external framework dependencies. Build the self-contained project before sharing.'
}

$assets = Get-Content -LiteralPath (Join-Path $appDirectory 'obj\project.assets.json') -Raw | ConvertFrom-Json
$buildTools = $assets.libraries.PSObject.Properties |
    Where-Object Name -Like 'Microsoft.Windows.SDK.BuildTools/*' |
    Select-Object -First 1
if (-not $buildTools) { throw 'Windows SDK BuildTools are missing. Restore and build AlertMM first.' }

$signTool = foreach ($folder in $assets.packageFolders.PSObject.Properties.Name) {
    $sdkBin = Join-Path (Join-Path $folder $buildTools.Value.path) 'bin'
    if (Test-Path -LiteralPath $sdkBin -PathType Container) {
        Get-ChildItem -LiteralPath $sdkBin -Filter 'signtool.exe' -File -Recurse |
            Where-Object { $_.Directory.Name -eq 'x64' }
    }
}
$signTool = $signTool | Select-Object -First 1
if (-not $signTool) { throw 'The x64 SignTool was not found in the restored Windows SDK BuildTools.' }

$friendlyName = 'AlertMM MSIX Signing'
$now = Get-Date
$certificates = @(Get-ChildItem -LiteralPath 'Cert:\CurrentUser\My' | Where-Object {
    $_.Subject -ceq $identity.Publisher -and $_.HasPrivateKey -and $_.NotBefore -le $now -and $_.NotAfter -gt $now
})
if ($CertificateThumbprint) {
    $certificates = @($certificates | Where-Object Thumbprint -EQ $CertificateThumbprint)
    if ($certificates.Count -ne 1) { throw 'The specified signing certificate is missing, expired or has a different publisher.' }
} else {
    $certificates = @($certificates | Where-Object FriendlyName -EQ $friendlyName)
    if ($certificates.Count -gt 1) { throw 'More than one signing certificate was found. Specify -CertificateThumbprint.' }
    if ($certificates.Count -eq 0) {
        if (-not $CreateSigningCertificate) {
            throw 'Run again with -CreateSigningCertificate to create the AlertMM signing key in your personal Windows certificate store.'
        }
        $certificates = @(New-SelfSignedCertificate -Type Custom -Subject $identity.Publisher -FriendlyName $friendlyName `
            -CertStoreLocation 'Cert:\CurrentUser\My' -KeyAlgorithm RSA -KeyLength 3072 -HashAlgorithm SHA256 `
            -KeyExportPolicy NonExportable -KeyUsage DigitalSignature -NotAfter $now.AddYears(5) `
            -TextExtension @('2.5.29.37={text}1.3.6.1.5.5.7.3.3', '2.5.29.19={text}'))
    }
}
$certificate = $certificates[0]

$stage = Join-Path $packagesDirectory ('.release-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $stage | Out-Null
try {
    $signedPackage = Join-Path $stage 'AlertMM.msix'
    $publicCertificate = Join-Path $stage 'AlertMM.cer'
    Copy-Item -LiteralPath $PackagePath -Destination $signedPackage
    & $signTool.FullName sign /fd SHA256 /sha1 $certificate.Thumbprint $signedPackage
    if ($LASTEXITCODE -ne 0) { throw 'SignTool could not sign the MSIX.' }

    [IO.File]::WriteAllBytes($publicCertificate, $certificate.Export('Cert'))
    [ordered] @{
        Version = $identity.Version
        PackageSha256 = (Get-FileHash -LiteralPath $signedPackage -Algorithm SHA256).Hash
        CertificateSha256 = (Get-FileHash -LiteralPath $publicCertificate -Algorithm SHA256).Hash
    } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $stage 'release.json') -Encoding ASCII
    foreach ($file in 'Install.cmd', 'Install.ps1', 'INSTALL.txt') {
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot $file) -Destination $stage
    }
    & (Join-Path $stage 'Install.ps1') -VerifyOnly

    $zip = Join-Path $stage "$releaseBase.zip"
    $files = @(Get-ChildItem -LiteralPath $stage -File | Select-Object -ExpandProperty FullName)
    Compress-Archive -LiteralPath $files -DestinationPath $zip -CompressionLevel Optimal
    $changes = [IO.File]::ReadAllText((Join-Path $root 'CHANGELOG.md'))
    $version = [regex]::Escape($identity.Version)
    $notes = [regex]::Match($changes, "(?ms)^## $version [^\n]*\n(.*?)(?=^## |\z)").Groups[1].Value.Trim()
    if (-not $notes) { throw 'Missing changelog entry for this version.' }
    $payload = [Text.Encoding]::UTF8.GetBytes(([ordered]@{
        Version = $identity.Version
        Notes = $notes
        ZipSha256 = (Get-FileHash -LiteralPath $zip).Hash
        PackageSha256 = (Get-FileHash -LiteralPath $signedPackage).Hash
    } | ConvertTo-Json -Compress))
    $key = [Security.Cryptography.X509Certificates.RSACertificateExtensions]::GetRSAPrivateKey($certificate)
    try {
        $signature = $key.SignData($payload, [Security.Cryptography.HashAlgorithmName]::SHA256, [Security.Cryptography.RSASignaturePadding]::Pkcs1)
    } finally { $key.Dispose() }
    $feed = Join-Path $stage 'alertmm-update.json'
    [ordered]@{
        Payload = [Convert]::ToBase64String($payload)
        Signature = [Convert]::ToBase64String($signature)
        Certificate = [Convert]::ToBase64String($certificate.Export('Cert'))
    } | ConvertTo-Json -Compress | Set-Content -LiteralPath $feed -Encoding ASCII
    if ((Get-Item -LiteralPath $feed).Length -gt 65536) { throw 'Release notes too long.' }
    $feedDirectory = Join-Path $packagesDirectory $releaseBase
    New-Item -Path $feedDirectory -ItemType Directory -Force | Out-Null
    Move-Item -LiteralPath $feed -Destination $feedDirectory
    Write-Host "Publish alertmm-update.json alongside the ZIP from $feedDirectory"
    Move-Item -LiteralPath $zip -Destination $releasePath
    Write-Host "Share this archive: $releasePath"
    Write-Host "Public certificate SHA-256: $((Get-FileHash -LiteralPath $publicCertificate).Hash)"
} finally {
    # Only the unique staging directory under the package output may be removed.
    $resolvedStage = (Resolve-Path -LiteralPath $stage).Path
    $resolvedParent = (Resolve-Path -LiteralPath $packagesDirectory).Path
    if ((Split-Path -Parent $resolvedStage) -eq $resolvedParent -and (Split-Path -Leaf $resolvedStage) -match '^\.release-[0-9a-f]{32}$') {
        Remove-Item -LiteralPath $resolvedStage -Recurse -Force
    }
}
