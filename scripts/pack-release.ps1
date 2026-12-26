<#
.SYNOPSIS
    Fuente única de verdad para compilar, validar y empaquetar Nullscent (Velopack + Portable).
    Compatible con Windows PowerShell 5.1, PowerShell 7+ y GitHub Actions.
#>
[CmdletBinding()]
param(
    [string]$Version = "",
    [ValidateSet("Stable", "Alpha", "Tester")]
    [string]$Channel = "Alpha",
    [string]$OutputDir = "",
    [string]$PreviousReleasesDir = "",
    [string]$SignScript = "",
    [switch]$SkipTests,
    [switch]$SkipVelopack,
    [switch]$SkipPortable,
    [switch]$AllowDirty
)

$ErrorActionPreference = "Stop"
$totalWatch = [System.Diagnostics.Stopwatch]::StartNew()
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$csprojPath = Join-Path $repoRoot "Nullscent\Nullscent.csproj"
$iconPath = Join-Path $repoRoot "Nullscent\Icon.ico"

function Resolve-ChannelId([string]$ch) {
    switch ($ch) {
        "Stable" { return "win-stable" }
        "Alpha"  { return "win-alpha" }
        "Tester" { return "win-tester" }
        default  { throw "Canal no soportado: $ch" }
    }
}

function Get-CsprojVersion([string]$path) {
    [xml]$xml = Get-Content $path
    $ver = ($xml.Project.PropertyGroup | Where-Object { $_.Version } | Select-Object -First 1).Version
    if ([string]::IsNullOrWhiteSpace($ver)) { throw "No se encontró <Version> en $path" }
    return $ver.Trim()
}

function Resolve-VpkCommand() {
    $cmd = Get-Command vpk -ErrorAction SilentlyContinue
    if ($cmd) { return @{ File = $cmd.Source; Prefix = @() } }
    return $null
}

# 1. Resolver versión SemVer2 y metadatos reales de Git (incluyendo estado dirty)
if ([string]::IsNullOrWhiteSpace($Version)) {
    $Version = Get-CsprojVersion $csprojPath
}
if ($Version -notmatch '^\d+\.\d+\.\d+(-[0-9A-Za-z\.-]+)?$') {
    throw "Versión SemVer2 inválida: '$Version'. Ejemplo válido: 0.1.4-alpha o 0.1.4-tester.1"
}

$channelId = Resolve-ChannelId $Channel
Push-Location $repoRoot
try {
    $gitSha = (git rev-parse --short=8 HEAD).Trim()
    if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($gitSha)) { $gitSha = "unknown" }
    $dirtyLines = @(git status --porcelain)
    $isDirty = $dirtyLines.Count -gt 0
} finally {
    Pop-Location
}

if ($isDirty -and -not $AllowDirty) {
    throw "El árbol de trabajo tiene cambios sin commit ($($dirtyLines.Count) rutas). Haz commit o usa -AllowDirty explícitamente."
}

$commitTag = if ($isDirty) { "$gitSha-dirty" } else { $gitSha }

if ([string]::IsNullOrWhiteSpace($OutputDir)) {
    $OutputDir = Join-Path $env:TEMP ("Nullscent-pack-$Version-" + [Guid]::NewGuid().ToString("N").Substring(0, 6))
}
$OutputDir = [System.IO.Path]::GetFullPath($OutputDir)
$stageDir = Join-Path $OutputDir "_stage"
$publishDir = Join-Path $stageDir "publish"
$portableStageDir = Join-Path $stageDir "portable"
$artifactsDir = Join-Path $OutputDir "artifacts"

New-Item -ItemType Directory -Force -Path $publishDir, $artifactsDir | Out-Null

Write-Host "=== Nullscent Packager ===" -ForegroundColor Cyan
Write-Host "Version:  $Version"
Write-Host "Channel:  $Channel ($channelId)"
Write-Host "Commit:   $commitTag"
Write-Host "Output:   $OutputDir"

$timings = [ordered]@{}

# 2. Compilación Debug + pruebas deterministas en carpeta temporal aislada
if (-not $SkipTests) {
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    $testOut = Join-Path $stageDir "debug-tests"
    Write-Host "`n[1/5] Compilando Debug y ejecutando --skin-tests..." -ForegroundColor Yellow
    dotnet build $csprojPath -c Debug -o $testOut --nologo -v minimal
    if ($LASTEXITCODE -ne 0) { throw "Falló la compilación Debug." }

    Push-Location $testOut
    try {
        dotnet Nullscent.dll --skin-tests
        if ($LASTEXITCODE -ne 0) { throw "Fallaron las pruebas deterministas (--skin-tests)." }
    } finally {
        Pop-Location
    }
    $sw.Stop()
    $timings["TestsSeconds"] = [Math]::Round($sw.Elapsed.TotalSeconds, 2)
    Write-Host "Pruebas deterministas OK ($($timings['TestsSeconds'])s)." -ForegroundColor Green
}

# 3. Publish Release (no single-file para maximizar eficiencia de parches delta de Velopack)
$sw = [System.Diagnostics.Stopwatch]::StartNew()
Write-Host "`n[2/5] Publicando Release win-x64 self-contained..." -ForegroundColor Yellow
dotnet publish $csprojPath `
    -c Release `
    -r win-x64 `
    --self-contained true `
    -p:PublishSingleFile=false `
    -p:DebugType=None `
    -p:DebugSymbols=false `
    -p:Version=$Version `
    -p:SourceRevisionId=$commitTag `
    -o $publishDir `
    --nologo -v minimal
if ($LASTEXITCODE -ne 0) { throw "Falló dotnet publish Release." }

# Verificar artefactos esenciales y ausencia de .pdb o datos personales
foreach ($req in @("Nullscent.exe", "bass.dll", "bassmix.dll", "fuente.otf", "ThirdPartyNotices.md", "Skins\Bars\NullscentSkin.json", "Skins\Circles\NullscentSkin.json")) {
    if (-not (Test-Path (Join-Path $publishDir $req))) {
        throw "Falta archivo requerido en publish: $req"
    }
}
Get-ChildItem -Path $publishDir -Recurse -Filter "*.pdb" | Remove-Item -Force -ErrorAction SilentlyContinue

# Etapa modular opcional de firma (lista para SignPath) sobre binarios antes de empaquetar
if (-not [string]::IsNullOrWhiteSpace($SignScript)) {
    Write-Host "`n[Sign] Ejecutando etapa modular de firma sobre binarios publicados..." -ForegroundColor Cyan
    & $SignScript -TargetPath $publishDir -Stage "PrePack"
    if ($LASTEXITCODE -ne 0) { throw "Falló la etapa de firma PrePack ($SignScript)." }
}
$sw.Stop()
$timings["PublishSeconds"] = [Math]::Round($sw.Elapsed.TotalSeconds, 2)

# 4. Empaquetado Velopack (full + delta + Setup.exe + releases.<channel>.json)
$velopackProduced = @()
if (-not $SkipVelopack) {
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    $vpk = Resolve-VpkCommand
    if ($null -eq $vpk) {
        throw "No se encontró 'vpk' en PATH. Instálalo con: dotnet tool install -g vpk (o usa -SkipVelopack para pruebas portables)."
    }

    Write-Host "`n[3/5] Empaquetando instalador y deltas con Velopack ($channelId)..." -ForegroundColor Yellow
    $vpkOut = Join-Path $stageDir "velopack"
    New-Item -ItemType Directory -Force -Path $vpkOut | Out-Null

    if (-not [string]::IsNullOrWhiteSpace($PreviousReleasesDir) -and (Test-Path $PreviousReleasesDir)) {
        Write-Host "Copiando artefactos previos para generación de parches delta desde: $PreviousReleasesDir"
        Get-ChildItem -Path $PreviousReleasesDir -File | Where-Object {
            $_.Name -like "*.nupkg" -or $_.Name -eq "releases.$channelId.json"
        } | ForEach-Object {
            Copy-Item -Path $_.FullName -Destination (Join-Path $vpkOut $_.Name) -Force
        }
    }

    & $vpk.File pack `
        --packId "Nullscent" `
        --packVersion $Version `
        --packDir $publishDir `
        --mainExe "Nullscent.exe" `
        --channel $channelId `
        --icon $iconPath `
        --outputDir $vpkOut
    if ($LASTEXITCODE -ne 0) { throw "Falló 'vpk pack'." }

    if (-not [string]::IsNullOrWhiteSpace($SignScript)) {
        Write-Host "`n[Sign] Ejecutando etapa modular de firma sobre instalador Velopack..." -ForegroundColor Cyan
        & $SignScript -TargetPath $vpkOut -Stage "PostPack"
        if ($LASTEXITCODE -ne 0) { throw "Falló la etapa de firma PostPack ($SignScript)." }
    }

    # Verificar que el manifiesto existe y referencia el paquete full de esta versión
    $manifestPath = Join-Path $vpkOut "releases.$channelId.json"
    if (-not (Test-Path $manifestPath)) {
        throw "Velopack no generó el manifiesto esperado: $manifestPath"
    }
    $manifestJson = Get-Content $manifestPath -Raw | ConvertFrom-Json
    $hasFullForVersion = @($manifestJson.Assets | Where-Object { $_.Version -eq $Version -and $_.Type -eq "Full" }).Count -gt 0
    if (-not $hasFullForVersion) {
        throw "El manifiesto $manifestPath no contiene un paquete Full válido para $Version."
    }

    # Copiar a artifacts los archivos de esta versión + manifiesto + Setup
    Get-ChildItem -Path $vpkOut -File | Where-Object {
        $_.Name -eq "releases.$channelId.json" -or
        $_.Name -like "*Setup.exe" -or
        $_.Name -like "*-$Version-*.nupkg"
    } | ForEach-Object {
        Copy-Item -Path $_.FullName -Destination (Join-Path $artifactsDir $_.Name) -Force
        $velopackProduced += $_.Name
    }

    $sw.Stop()
    $timings["VelopackSeconds"] = [Math]::Round($sw.Elapsed.TotalSeconds, 2)
}

# 5. Empaquetado Portable (autocontenido con marcador explícito portable.txt)
$portableZipName = "Nullscent-$Version-win-x64-portable.zip"
if (-not $SkipPortable) {
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    Write-Host "`n[4/5] Empaquetando distribución portable ($portableZipName)..." -ForegroundColor Yellow
    $portableRoot = Join-Path $portableStageDir "Nullscent-$Version-portable"
    New-Item -ItemType Directory -Force -Path $portableRoot | Out-Null
    Copy-Item -Path (Join-Path $publishDir "*") -Destination $portableRoot -Recurse -Force

    # Marcador explícito que activa NullscentRuntimeMode.Portable en NullscentPaths
    $markerContent = "Nullscent Portable Mode ($Version, commit $commitTag)`r`nDelete this file only if you want to switch to standard LocalAppData storage.`r`n"
    [System.IO.File]::WriteAllText((Join-Path $portableRoot "portable.txt"), $markerContent, [System.Text.UTF8Encoding]::new($false))

    $portableZipPath = Join-Path $artifactsDir $portableZipName
    if (Test-Path $portableZipPath) { Remove-Item -Force $portableZipPath }
    Compress-Archive -Path $portableRoot -DestinationPath $portableZipPath -CompressionLevel Optimal
    $sw.Stop()
    $timings["PortableSeconds"] = [Math]::Round($sw.Elapsed.TotalSeconds, 2)
}

# 6. Generar SHA256SUMS.txt y build-summary.json
Write-Host "`n[5/5] Generando SHA256SUMS.txt y resumen de compilación..." -ForegroundColor Yellow
$artifactFiles = @(Get-ChildItem -Path $artifactsDir -File | Where-Object { $_.Name -ne "SHA256SUMS.txt" -and $_.Name -ne "build-summary.json" } | Sort-Object Name)
$sumLines = New-Object System.Collections.Generic.List[string]
$artifactSummary = New-Object System.Collections.Generic.List[object]

foreach ($file in $artifactFiles) {
    $hash = (Get-FileHash -Path $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    $sumLines.Add("$hash  $($file.Name)")
    $artifactSummary.Add([ordered]@{
        Name = $file.Name
        SizeBytes = $file.Length
        SizeMB = [Math]::Round($file.Length / 1MB, 2)
        Sha256 = $hash
    })
}

$sumsPath = Join-Path $artifactsDir "SHA256SUMS.txt"
[System.IO.File]::WriteAllLines($sumsPath, $sumLines, [System.Text.UTF8Encoding]::new($false))

$totalWatch.Stop()
$timings["TotalSeconds"] = [Math]::Round($totalWatch.Elapsed.TotalSeconds, 2)

$summary = [ordered]@{
    Version = $Version
    Channel = $Channel
    ChannelId = $channelId
    Commit = $commitTag
    IsDirty = $isDirty
    GeneratedUtc = (Get-Date).ToUniversalTime().ToString("o")
    Timings = $timings
    ArtifactsDirectory = $artifactsDir
    Artifacts = $artifactSummary
}

$summaryPath = Join-Path $OutputDir "build-summary.json"
[System.IO.File]::WriteAllText($summaryPath, ($summary | ConvertTo-Json -Depth 5), [System.Text.UTF8Encoding]::new($false))

# Limpiar staging intermedio para dejar solo artifacts y summary
Remove-Item -Recurse -Force $stageDir -ErrorAction SilentlyContinue

Write-Host "`n=== Resumen de empaquetado ===" -ForegroundColor Green
Write-Host "Versión: $Version | Canal: $Channel ($channelId) | Commit: $commitTag | Total: $($timings['TotalSeconds'])s"
foreach ($item in $artifactSummary) {
    Write-Host ("  - {0,-48} {1,7:N2} MB" -f $item.Name, $item.SizeMB)
}
Write-Host "SHA256SUMS: $sumsPath"
Write-Host "Summary:    $summaryPath"
