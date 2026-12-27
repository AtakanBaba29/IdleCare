[CmdletBinding()]
param([Parameter(Mandatory)][string]$Installer)

$ErrorActionPreference = 'Stop'
$setup = Get-Item -LiteralPath $Installer
if ($setup.Name -cnotmatch '^IdleCare-(\d+\.\d+\.\d+)-Setup\.exe$') { throw 'Unexpected installer name.' }
$version = $Matches[1]
if ($setup.VersionInfo.FileVersion.Trim() -ne "$version.0" -or $setup.Length -le 0 -or $setup.Length -gt 180MB) {
    throw 'Check installer version and size.'
}
$hash = (Get-FileHash -LiteralPath $setup.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
$manifest = [ordered]@{
    tag_name = "v$version"
    draft = $false
    prerelease = $false
    assets = @([ordered]@{
        name = $setup.Name
        browser_download_url = "https://github.com/AtakanBaba29/IdleCare/releases/download/v$version/$($setup.Name)"
        size = $setup.Length
        digest = "sha256:$hash"
    })
}
$output = Join-Path $setup.DirectoryName 'IdleCare-update.json'
[IO.File]::WriteAllText($output, ($manifest | ConvertTo-Json -Depth 4), [Text.UTF8Encoding]::new($false))
Write-Output $output
