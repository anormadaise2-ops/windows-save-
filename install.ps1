$ErrorActionPreference = 'Stop'

$repository = 'anormadaise2-ops/windows-save-'
$releaseApi = "https://api.github.com/repos/$repository/releases/latest"
$release = Invoke-RestMethod -UseBasicParsing -Uri $releaseApi -Headers @{ 'User-Agent' = 'WindowsBaseline-Installer' }

$archiveAsset = $release.assets | Where-Object { $_.name -eq 'WindowsBaseline-win-x64.zip' } | Select-Object -First 1
$checksumAsset = $release.assets | Where-Object { $_.name -eq 'SHA256SUMS.txt' } | Select-Object -First 1

if (-not $archiveAsset) { throw "Archive WindowsBaseline-win-x64.zip introuvable dans la release $($release.tag_name)." }
if (-not $checksumAsset) { throw "Fichier SHA256SUMS.txt introuvable dans la release $($release.tag_name)." }

$tempDirectory = Join-Path $env:TEMP ('WindowsBaseline-install-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force -Path $tempDirectory | Out-Null

try {
    $archivePath = Join-Path $tempDirectory 'WindowsBaseline-win-x64.zip'
    $checksumPath = Join-Path $tempDirectory 'SHA256SUMS.txt'

    Invoke-WebRequest -UseBasicParsing -Uri $archiveAsset.browser_download_url -OutFile $archivePath
    Invoke-WebRequest -UseBasicParsing -Uri $checksumAsset.browser_download_url -OutFile $checksumPath

    $checksumText = Get-Content -Raw -LiteralPath $checksumPath
    $match = [regex]::Match($checksumText, '(?im)^([0-9a-f]{64})\s+\*?WindowsBaseline-win-x64\.zip\s*$')
    if (-not $match.Success) { throw 'Somme SHA-256 absente ou invalide dans SHA256SUMS.txt.' }

    $expectedHash = $match.Groups[1].Value.ToLowerInvariant()
    $actualHash = (Get-FileHash -LiteralPath $archivePath -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($actualHash -ne $expectedHash) {
        throw 'La verification SHA-256 a echoue. L archive n a pas ete installee.'
    }

    Get-Process -Name 'WindowsBaseline' -ErrorAction SilentlyContinue |
        Stop-Process -Force -ErrorAction SilentlyContinue

    $versionFolder = $release.tag_name -replace '[^A-Za-z0-9._-]', '_'
    $installDirectory = Join-Path $env:LOCALAPPDATA ("Programs\WindowsBaseline\$versionFolder")
    $stagingDirectory = Join-Path $tempDirectory 'application'
    $backupDirectory = Join-Path $env:LOCALAPPDATA ("Programs\WindowsBaseline\$versionFolder.previous")

    New-Item -ItemType Directory -Force -Path $stagingDirectory | Out-Null
    Expand-Archive -LiteralPath $archivePath -DestinationPath $stagingDirectory -Force

    if (-not (Test-Path -LiteralPath (Join-Path $stagingDirectory 'WindowsBaseline.exe'))) {
        throw 'L archive publiee ne contient pas WindowsBaseline.exe.'
    }

    if (Test-Path -LiteralPath $installDirectory) {
        if (Test-Path -LiteralPath $backupDirectory) {
            Remove-Item -LiteralPath $backupDirectory -Recurse -Force -ErrorAction SilentlyContinue
        }
        Move-Item -LiteralPath $installDirectory -Destination $backupDirectory -Force
    }

    try {
        Move-Item -LiteralPath $stagingDirectory -Destination $installDirectory -Force
    }
    catch {
        if (Test-Path -LiteralPath $backupDirectory) {
            Move-Item -LiteralPath $backupDirectory -Destination $installDirectory -Force
        }
        throw
    }

    if (Test-Path -LiteralPath $backupDirectory) {
        Remove-Item -LiteralPath $backupDirectory -Recurse -Force -ErrorAction SilentlyContinue
    }

    Write-Host "WindowsBaseline $($release.tag_name) installe dans : $installDirectory"
    Write-Host 'Lancez WindowsBaseline.exe. Windows demandera une confirmation administrateur.'
}
finally {
    Remove-Item -LiteralPath $tempDirectory -Recurse -Force -ErrorAction SilentlyContinue
}
