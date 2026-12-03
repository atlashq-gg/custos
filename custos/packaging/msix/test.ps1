# Tests the MSIX package of build.ps1: installs it, examines the installed package, and removes it.
# Windows installs only a signed package, so the test signs a copy with a temporary certificate. The
# test needs administrator rights, to trust that certificate.
#
#   test.ps1 -Package Custos.msix
param(
    [Parameter(Mandatory)] [string] $Package
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'sdk.ps1')
Add-Type -AssemblyName System.IO.Compression.FileSystem

function Fail([string] $message) {
    throw "FAIL: $message"
}

# The subject of the certificate must be the publisher of the package.
$zip = [IO.Compression.ZipFile]::OpenRead((Resolve-Path $Package).Path)
try {
    $reader = [IO.StreamReader]::new($zip.GetEntry('AppxManifest.xml').Open())
    [xml] $manifest = $reader.ReadToEnd()
    $reader.Dispose()
}
finally {
    $zip.Dispose()
}
$identity = $manifest.Package.Identity

$work = Join-Path ([IO.Path]::GetTempPath()) ([Guid]::NewGuid())
New-Item -ItemType Directory -Path $work | Out-Null
$certificate = New-SelfSignedCertificate -Type CodeSigningCert -Subject $identity.Publisher `
    -CertStoreLocation Cert:\CurrentUser\My -NotAfter (Get-Date).AddHours(1)
$trusted = "Cert:\LocalMachine\TrustedPeople\$($certificate.Thumbprint)"
try {
    $pfx = Join-Path $work 'test.pfx'
    $password = ConvertTo-SecureString -String ([Guid]::NewGuid()) -Force -AsPlainText
    Export-PfxCertificate -Cert $certificate -FilePath $pfx -Password $password | Out-Null
    Import-PfxCertificate -FilePath $pfx -CertStoreLocation Cert:\LocalMachine\TrustedPeople `
        -Password $password | Out-Null

    $signed = Join-Path $work 'signed.msix'
    Copy-Item $Package $signed
    & (Find-SdkTool signtool.exe) sign /fd SHA256 /sha1 $certificate.Thumbprint /s My $signed
    if ($LASTEXITCODE -ne 0) {
        Fail "signtool failed with exit code $LASTEXITCODE."
    }

    Add-AppxPackage -Path $signed
    $installed = Get-AppxPackage -Name $identity.Name
    if (-not $installed) {
        Fail "Windows did not install the package $($identity.Name)."
    }
    try {
        if ($installed.Version -ne $identity.Version) {
            Fail "The installed version is $($installed.Version), not $($identity.Version)."
        }
        if (-not (Test-Path (Join-Path $installed.InstallLocation 'custos.exe'))) {
            Fail 'The installed package has no custos.exe.'
        }
        $protocols = (Get-AppxPackageManifest -Package $installed.PackageFullName).Package.Applications.
            Application.Extensions.Extension.Protocol.Name
        if ($protocols -notcontains 'custos') {
            Fail 'The installed package does not register the custos:// scheme.'
        }
        Write-Output "OK: $($installed.PackageFullName)"
    }
    finally {
        Remove-AppxPackage -Package $installed.PackageFullName
    }
}
finally {
    Remove-Item -Force -ErrorAction SilentlyContinue $trusted
    Remove-Item -Force $certificate.PSPath
    Remove-Item -Recurse -Force $work
}
