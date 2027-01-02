<#
.SYNOPSIS
    Pruebas positivas y negativas deterministas para las guardas de privacidad e integridad
    de scripts/pack-release.ps1. Utiliza exclusivamente fixtures sintéticos en %TEMP%.
#>
[CmdletBinding()]
param()

$ErrorActionPreference = "Stop"
$packScriptPath = Join-Path $PSScriptRoot "pack-release.ps1"
$src = Get-Content $packScriptPath -Raw

$fnStart = $src.IndexOf("function Test-ProhibitedRelativePath")
$fnEnd = $src.IndexOf("# 1. Resolver versión SemVer2")
if ($fnStart -lt 0 -or $fnEnd -le $fnStart) {
    throw "No se pudieron extraer las funciones de validación de $packScriptPath"
}
Invoke-Expression $src.Substring($fnStart, $fnEnd - $fnStart)

function Assert-True([bool]$condition, [string]$message) {
    if (-not $condition) { throw "ASSERT FAILED: $message" }
}

function Assert-Throws([scriptblock]$block, [string]$message) {
    $threw = $false
    try { & $block } catch { $threw = $true }
    if (-not $threw) { throw "ASSERT FAILED (expected throw): $message" }
}

$tmpRoot = Join-Path $env:TEMP ("nullscent-pack-tests-" + [Guid]::NewGuid().ToString("N").Substring(0, 6))
New-Item -ItemType Directory -Force -Path $tmpRoot | Out-Null

try {
    # 1. Caso positivo: staging limpio con binarios sintéticos + Skins Bars y Circles
    $cleanDir = Join-Path $tmpRoot "clean_stage"
    New-Item -ItemType Directory -Force -Path (Join-Path $cleanDir "Skins\Bars"), (Join-Path $cleanDir "Skins\Circles") | Out-Null
    Set-Content -Path (Join-Path $cleanDir "Nullscent.exe") -Value "MZ" -Encoding ASCII
    Set-Content -Path (Join-Path $cleanDir "bass.dll") -Value "bin" -Encoding ASCII
    Set-Content -Path (Join-Path $cleanDir "ThirdPartyNotices.md") -Value "notices" -Encoding UTF8
    Set-Content -Path (Join-Path $cleanDir "Skins\Bars\NullscentSkin.json") -Value "{}" -Encoding UTF8
    Set-Content -Path (Join-Path $cleanDir "Skins\Circles\NullscentSkin.json") -Value "{}" -Encoding UTF8

    Assert-CleanDistributionTree -rootDir $cleanDir -allowPortableMarker $false
    Set-Content -Path (Join-Path $cleanDir "portable.txt") -Value "portable" -Encoding UTF8
    Assert-CleanDistributionTree -rootDir $cleanDir -allowPortableMarker $true
    Assert-Throws { Assert-CleanDistributionTree -rootDir $cleanDir -allowPortableMarker $false } "portable.txt debe rechazarse cuando allowPortableMarker=false"
    Remove-Item -Force (Join-Path $cleanDir "portable.txt")

    # 2. Casos negativos en staging: inyectar archivos prohibidos sintéticos uno por uno
    $forbiddenCases = @(
        @{ Rel = "settings.json";                Desc = "settings.json de usuario" },
        @{ Rel = "play_history.jsonl";           Desc = "play_history.jsonl de usuario" },
        @{ Rel = "practice-data.json";           Desc = "practice-data.json de usuario" },
        @{ Rel = "unified-scores-cache.json";    Desc = "unified-scores-cache.json de usuario" },
        @{ Rel = "scores.json";                  Desc = "scores.json de usuario" },
        @{ Rel = "nullscent_log.txt";            Desc = "log de ejecución" },
        @{ Rel = "Logs\session.log";             Desc = "carpeta Logs" },
        @{ Rel = "Profiles\practice.json";       Desc = "carpeta Profiles de usuario" },
        @{ Rel = "HudPresets\custom.json";       Desc = "carpeta HudPresets de usuario" },
        @{ Rel = "Skins\ExternalSkin\skin.ini";  Desc = "skin externa no integrada" },
        @{ Rel = "Nullscent.pdb";                Desc = "símbolos PDB" },
        @{ Rel = "AGENTS.md";                    Desc = "instrucciones de agentes" },
        @{ Rel = "osu!.db";                      Desc = "base de datos externa osu!.db" },
        @{ Rel = "cert.pfx";                     Desc = "certificado privado .pfx" },
        @{ Rel = ".env.local";                   Desc = "archivo .env privado" }
    )

    foreach ($c in $forbiddenCases) {
        $caseDir = Join-Path $tmpRoot ("neg_" + [Guid]::NewGuid().ToString("N").Substring(0, 6))
        Copy-Item -Path $cleanDir -Destination $caseDir -Recurse -Force
        $injPath = Join-Path $caseDir $c.Rel
        New-Item -ItemType Directory -Force -Path (Split-Path $injPath -Parent) | Out-Null
        Set-Content -Path $injPath -Value "synthetic-test-payload" -Encoding UTF8
        Assert-Throws { Assert-CleanDistributionTree -rootDir $caseDir -allowPortableMarker $false } "Debe bloquear $($c.Desc) ($($c.Rel))"
    }

    # 3. Validación de ZIP limpio y ZIP contaminado
    $cleanZip = Join-Path $tmpRoot "clean.zip"
    Compress-Archive -Path $cleanDir -DestinationPath $cleanZip -Force
    Assert-CleanArchive -archivePath $cleanZip -allowPortableMarker $false

    $dirtyDir = Join-Path $tmpRoot "dirty_zip_src"
    Copy-Item -Path $cleanDir -Destination $dirtyDir -Recurse -Force
    Set-Content -Path (Join-Path $dirtyDir "play_history.jsonl") -Value "{}" -Encoding UTF8
    $dirtyZip = Join-Path $tmpRoot "dirty.zip"
    Compress-Archive -Path $dirtyDir -DestinationPath $dirtyZip -Force
    Assert-Throws { Assert-CleanArchive -archivePath $dirtyZip -allowPortableMarker $false } "ZIP con play_history.jsonl debe bloquearse"

    # 4. Path traversal en entrada de archivo comprimido
    $travReason = Test-ProhibitedRelativePath "../outside/secret.txt" $false
    Assert-True ($null -ne $travReason) "Debe rechazar rutas con path traversal"

    Write-Host "[PackagingTests] 17/17 positive & negative distribution safety checks passed." -ForegroundColor Green
}
finally {
    if (Test-Path $tmpRoot) { Remove-Item -Recurse -Force $tmpRoot -ErrorAction SilentlyContinue }
}
