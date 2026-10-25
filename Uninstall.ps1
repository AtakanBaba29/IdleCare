<#
IdleCare uninstaller launcher.
Run this file from the folder containing IdleCare.ps1, or keep it beside the installed script.
#>
#requires -Version 5.1

$ErrorActionPreference = 'Stop'
$installedScript = Join-Path $env:ProgramFiles 'IdleCare\IdleCare.ps1'
$localScript = Join-Path $PSScriptRoot 'IdleCare.ps1'
$targetScript = if (Test-Path -LiteralPath $localScript -PathType Leaf) { $localScript } else { $installedScript }

if (-not (Test-Path -LiteralPath $targetScript -PathType Leaf)) {
    Write-Error 'IdleCare.ps1 bulunamadı. Uninstall.ps1 dosyasını IdleCare.ps1 ile aynı klasöre koy veya programı önce kur.'
    exit 1
}

$powerShellExe = Join-Path $env:WINDIR 'System32\WindowsPowerShell\v1.0\powershell.exe'
$argumentLine = '-NoProfile -ExecutionPolicy Bypass -File "{0}" -Uninstall' -f $targetScript
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$principal = New-Object Security.Principal.WindowsPrincipal($identity)
$isAdmin = $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)

if ($isAdmin) {
    & $powerShellExe -NoProfile -ExecutionPolicy Bypass -File $targetScript -Uninstall
    exit $LASTEXITCODE
}

$process = Start-Process -FilePath $powerShellExe -Verb RunAs -ArgumentList $argumentLine -Wait -PassThru
exit $process.ExitCode

