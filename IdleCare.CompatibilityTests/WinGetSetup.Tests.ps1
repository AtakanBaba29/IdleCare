# Installer-only checks. Mock deployment and registration, never change Windows packages.
param([string]$BundleDirectory)
$ErrorActionPreference = 'Stop'
$helper = [scriptblock]::Create([IO.File]::ReadAllText((Join-Path $PSScriptRoot '..\IdleCare.Installer\WinGet.ps1')))
$state = @{ Alias = $false; Registered = $false; Staged = $false; Calls = 0; FailCheck = $false }
function Get-AppxPackage($Name) {
    if ($state.FailCheck) { throw 'Could not query packages' }
    if ($state.Registered -and $Name -eq 'Microsoft.DesktopAppInstaller') {
        [pscustomobject]@{ PackageFamilyName = 'Microsoft.DesktopAppInstaller_8wekyb3d8bbwe'; Status = 'Ok'; InstallLocation = 'C:\TestPackage' }
    }
}
function Test-Path($LiteralPath, $PathType) {
    if ($LiteralPath -eq 'C:\TestPackage\winget.exe') { return $state.Registered -and !$state.MissingBinary }
    return $state.Alias
}
function Add-AppxPackage([switch]$RegisterByFamilyName, $MainPackage, $Path) {
    $state.Calls++
    if ($RegisterByFamilyName) {
        if ($state.Concurrent) {
            $state.Registered = $true
            throw 'Registered by another process'
        }
        if (!$state.Staged -or $MainPackage -ne 'Microsoft.DesktopAppInstaller_8wekyb3d8bbwe') { throw 'Not staged' }
    } elseif (!$BundleDirectory -or !$Path.EndsWith('Microsoft.DesktopAppInstaller_8wekyb3d8bbwe.msixbundle')) {
        throw 'Unexpected bundle'
    }
    $state.Registered = $true
}
function Confirm-SetupResult($Mode, $Expected, $Calls, $Name) {
    $actual = & $helper -Mode $Mode
    if ($actual -ne $Expected -or $state.Calls -ne $Calls) {
        throw "$Name returned $actual with $($state.Calls) deployment calls"
    }
    Write-Output "PASS $Name"
}
Confirm-SetupResult Check 10 0 'Missing package, no installation during detection'
$state.FailCheck = $true
Confirm-SetupResult Check 20 0 'Failed detection is distinct from absence'
$state.FailCheck = $false
Confirm-SetupResult Register 10 1 'Unstaged package needs download'
$state.Staged = $true
Confirm-SetupResult Register 0 2 'Staged package registered without download'
Confirm-SetupResult Check 0 2 'Registered package with disabled alias'
$state.Alias = $true
Confirm-SetupResult Install 0 2 'WinGet appeared before deployment, no reinstall'
$state.MissingBinary = $true
Confirm-SetupResult Check 10 2 'A stale alias does not hide a missing WinGet executable'
$state.MissingBinary = $false
$state.Registered = $false
$state.Concurrent = $true
Confirm-SetupResult Register 0 3 'Concurrent registration avoids another download'
$state.Concurrent = $false
$state.Registered = $false
if ($BundleDirectory) {
    Push-Location -LiteralPath $BundleDirectory
    try {
        Confirm-SetupResult Install 0 4 'Signed Microsoft App Installer bundle accepted without deploying'
    } finally { Pop-Location }
    $state.Registered = $false
}
$fixture = Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString('N'))
$file = Join-Path $fixture 'Microsoft.DesktopAppInstaller_8wekyb3d8bbwe.msixbundle'
$null = New-Item -ItemType Directory -Path $fixture
Push-Location -LiteralPath $fixture
try {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = [IO.Compression.ZipFile]::Open($file, 'Create')
    try {
        $writer = [IO.StreamWriter]::new($zip.CreateEntry('AppxMetadata/AppxBundleManifest.xml').Open())
        try { $writer.Write('<Bundle><Identity Name="Other.Package" /></Bundle>') } finally { $writer.Dispose() }
    } finally { $zip.Dispose() }
    $expectedCalls = $state.Calls
    $state.Signature = 'NotSigned'
    function Get-AuthenticodeSignature($LiteralPath) {
        $state.Checked = $true
        [pscustomobject]@{ Status = $state.Signature; SignerCertificate = @{ Subject = 'O=Microsoft Corporation' } }
    }
    Confirm-SetupResult Install 20 $expectedCalls 'Unsigned bundle rejected before deployment'
    if (!$state.Checked) { throw 'Signature was not checked' }
    $state.Signature = 'Valid'
    Confirm-SetupResult Install 20 $expectedCalls 'Unexpected package identity rejected before deployment'
} finally {
    Pop-Location
    Remove-Item -LiteralPath $file
    Remove-Item -LiteralPath $fixture
}
