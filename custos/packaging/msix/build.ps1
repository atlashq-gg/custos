# Makes the MSIX package of Custos for the Microsoft Store. The package is not signed: the Store
# signs it at certification.
#
#   build.ps1 -Version 1.4.0.0 -Executable custos.exe -Output Custos.msix `
#     -IdentityName <name> -Publisher CN=<id> -PublisherDisplayName <name>
#
# The Store refuses 0 in the first part of the version, and reserves the fourth part, which must be 0.
param(
    [Parameter(Mandatory)] [string] $Version,
    [Parameter(Mandatory)] [string] $Executable,
    [Parameter(Mandatory)] [string] $Output,
    [Parameter(Mandatory)] [string] $IdentityName,
    [Parameter(Mandatory)] [string] $Publisher,
    [Parameter(Mandatory)] [string] $PublisherDisplayName
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'sdk.ps1')

if ($Version -notmatch '^[1-9]\d*\.\d+\.\d+\.0$') {
    throw "The MSIX version $Version is not X.Y.Z.0 with X above 0."
}

$icons = Join-Path $PSScriptRoot '..\..\crates\custos-app\icons'
$stage = Join-Path ([IO.Path]::GetTempPath()) ([Guid]::NewGuid())
New-Item -ItemType Directory -Path (Join-Path $stage 'Assets') | Out-Null
try {
    Copy-Item $Executable (Join-Path $stage 'custos.exe')
    foreach ($logo in 'Square44x44Logo.png', 'Square150x150Logo.png', 'StoreLogo.png') {
        Copy-Item (Join-Path $icons $logo) (Join-Path $stage 'Assets')
    }

    $escape = { param($value) [Security.SecurityElement]::Escape($value) }
    $manifest = (Get-Content -Raw (Join-Path $PSScriptRoot 'AppxManifest.xml')).
        Replace('@VERSION@', $Version).
        Replace('@IDENTITY_NAME@', (& $escape $IdentityName)).
        Replace('@PUBLISHER@', (& $escape $Publisher)).
        Replace('@PUBLISHER_DISPLAY_NAME@', (& $escape $PublisherDisplayName))
    if ($manifest -match '@[A-Z_]+@') {
        throw "The manifest has a token with no value: $($Matches[0])."
    }
    Set-Content -Path (Join-Path $stage 'AppxManifest.xml') -Value $manifest -Encoding utf8

    & (Find-SdkTool makeappx.exe) pack /d $stage /p $Output /o
    if ($LASTEXITCODE -ne 0) {
        throw "makeappx failed with exit code $LASTEXITCODE."
    }
}
finally {
    Remove-Item -Recurse -Force $stage
}
