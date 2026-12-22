$ErrorActionPreference = 'Stop'
$repository = 'anormadaise2-ops/windows-save-'
$releaseApi = "https://api.github.com/repos/$repository/releases/latest"

$release = Invoke-RestMethod -Uri $releaseApi -Headers @{ 'User-Agent' = 'WindowsBaseline-Installer' }
$archiveAsset = $release.assets | Where-Object { $_.name -eq 'WindowsBaseline-win-x64.zip' } | Select-Object -First 1
$checksumAsset = $release.assets | Where-Object { $_.name -eq 'SHA256SUMS.txt' } | Select-Object -First 1
if (-not $archiveAsset -or -not $checksumAsset) {
    throw 'La derniere release ne contient pas l archive ou le fichier de sommes de controle.'
}

$tempDirectory = Join-Path $env:TEMP ("WindowsBaseline-install-" + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $tempDirectory | Out-Null

try {
    $archivePath = Join-Path $tempDirectory $archiveAsset.name
    $checksumPath = Join-Path $tempDirectory $checksumAsset.name
    Invoke-WebRequest -UseBasicParsing -Uri $archiveAsset.browser_download_url -OutFile $archivePath
    Invoke-WebRequest -UseBasicParsing -Uri $checksumAsset.browser_download_url -OutFile $checksumPath

    $pattern = '(?im)^([0-9a-f]{64})\s+\*?' + [regex]::Escape($archiveAsset.name) + '\s*$'
    $match = [regex]::Match((Get-Content -Raw -LiteralPath $checksumPath), $pattern)
    if (-not $match.Success) {
        throw 'Somme de contrôle absente ou invalide.'
    }

    $expectedHash = $match.Groups[1].Value.ToLowerInvariant()
    $actualHash = (Get-FileHash -LiteralPath $archivePath -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($actualHash -ne $expectedHash) {
        throw 'La verification SHA-256 a echoue. Archive non installee.'
    }

    $versionFolder = $release.tag_name -replace '[^A-Za-z0-9._-]', '_'
    $installDirectory = Join-Path $env:LOCALAPPDATA "Programs\WindowsBaseline\$versionFolder"
    New-Item -ItemType Directory -Force -Path $installDirectory | Out-Null
    Expand-Archive -LiteralPath $archivePath -DestinationPath $installDirectory -Force

    Write-Host "WindowsBaseline $($release.tag_name) installé dans : $installDirectory"
    Write-Host 'Lancez WindowsBaseline.exe ; Windows demandera une confirmation administrateur.'
}
finally {
    Remove-Item -LiteralPath $tempDirectory -Recurse -Force -ErrorAction SilentlyContinue
}
