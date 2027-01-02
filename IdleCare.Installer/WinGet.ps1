# Embedded by Inno Setup. Run as the user who started Setup, never from PATH.
# Return 0 for present, 10 for missing, 20 for an inconclusive check or failure.
param([ValidateSet('Check', 'Register', 'Install')][string]$Mode = 'Check')

$ErrorActionPreference = 'Stop'
$family = 'Microsoft.DesktopAppInstaller_8wekyb3d8bbwe'

function Test-IdleCareWinGet {
    $app = Get-AppxPackage -Name Microsoft.DesktopAppInstaller |
        Where-Object { $_.PackageFamilyName -eq $family -and $_.Status -eq 'Ok' } |
        Select-Object -First 1
    # A WindowsApps alias may be stale or disabled. IdleCare can use the registered executable directly.
    if (!$app -or [string]::IsNullOrWhiteSpace($app.InstallLocation)) { return $false }
    return Test-Path -LiteralPath (Join-Path $app.InstallLocation 'winget.exe') -PathType Leaf
}

function Install-IdleCareWinGetBundle {
    $file = Join-Path $PWD 'Microsoft.DesktopAppInstaller_8wekyb3d8bbwe.msixbundle'
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $archive = [IO.Compression.ZipFile]::OpenRead($file)
    try {
        $signature = Get-AuthenticodeSignature -LiteralPath $file
        if ($signature.Status -ne 'Valid' -or
            $signature.SignerCertificate.Subject -notmatch '(^|, )O=Microsoft Corporation(,|$)') {
            throw 'Unexpected App Installer signer.'
        }
        $stream = $archive.GetEntry('AppxMetadata/AppxBundleManifest.xml').Open()
        try {
            $manifest = [xml]::new()
            $manifest.XmlResolver = $null
            $manifest.Load($stream)
            $identity = $manifest.Bundle.Identity
            if ($identity.Name -cne 'Microsoft.DesktopAppInstaller' -or
                $identity.Publisher -cne 'CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US') {
                throw 'Unexpected App Installer identity.'
            }
        } finally { $stream.Dispose() }
        # Keep the verified bundle open for reading until Windows finishes deployment.
        $null = Add-AppxPackage -Path $file
    } finally { $archive.Dispose() }
}

try {
    if (Test-IdleCareWinGet) { return 0 }
    if ($Mode -eq 'Check') { return 10 }
    if ($Mode -eq 'Register') {
        # The package may be staged but not registered yet on a new Windows profile.
        try { $null = Add-AppxPackage -RegisterByFamilyName -MainPackage $family }
        catch { } # Windows may have registered the package concurrently. Check again before downloading.
    } else {
        Install-IdleCareWinGetBundle
    }
    if (Test-IdleCareWinGet) { return 0 }
    return 10
} catch { return 20 }
