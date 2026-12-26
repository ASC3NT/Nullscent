<#
.SYNOPSIS
    Publica una compilación del canal Tester exclusivamente mediante GitHub Releases y GitHub CLI (gh),
    reutilizando scripts/pack-release.ps1 con numeración automática, -DryRun, -KeepLast y retención segura.
#>
[CmdletBinding()]
param(
    [string]$BaseVersion = "",
    [string]$Version = "",
    [ValidateRange(1, 50)]
    [int]$KeepLast = 5,
    [string]$Repo = "ASC3NT/Nullscent",
    [switch]$DryRun,
    [switch]$AllowDirty,
    [switch]$SkipTests,
    [switch]$SkipVelopack
)

$ErrorActionPreference = "Stop"
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$csprojPath = Join-Path $repoRoot "Nullscent\Nullscent.csproj"
$packScript = Join-Path $PSScriptRoot "pack-release.ps1"
$lockFile = Join-Path $env:TEMP "nullscent-publish-tester.lock"
$channelId = "win-tester"

# Patrón estricto exclusivo del canal Tester: jamás coincide con Alpha ni Stable
$testerTagRegex = '^v(\d+\.\d+\.\d+)-tester\.(\d+)$'

function Acquire-PublishLock([string]$path) {
    if (Test-Path $path) {
        $existing = Get-Content $path -Raw -ErrorAction SilentlyContinue
        if ($existing -match 'PID=(\d+)') {
            $ownerPid = [int]$Matches[1]
            if (Get-Process -Id $ownerPid -ErrorAction SilentlyContinue) {
                throw "Ya existe una publicación Tester en curso (PID $ownerPid). Aborta para evitar colisiones."
            }
        }
        Remove-Item -Force $path -ErrorAction SilentlyContinue
    }
    $content = "PID=$PID`nStartedUtc=$((Get-Date).ToUniversalTime().ToString('o'))`n"
    [System.IO.File]::WriteAllText($path, $content, [System.Text.UTF8Encoding]::new($false))
}

function Get-BaseCoreVersion([string]$path) {
    [xml]$xml = Get-Content $path
    $ver = ($xml.Project.PropertyGroup | Where-Object { $_.Version } | Select-Object -First 1).Version.Trim()
    if ($ver -match '^(\d+\.\d+\.\d+)') { return $Matches[1] }
    throw "No se pudo extraer major.minor.patch de '$ver'."
}

function Get-GitHubReleasesSafe([string]$repoSlug) {
    $raw = gh release list --repo $repoSlug --limit 100 --json tagName,isPrerelease,isDraft,publishedAt 2>&1
    if ($LASTEXITCODE -ne 0) {
        throw "No se pudo consultar las releases de GitHub ($repoSlug): $raw"
    }
    $parsed = $raw | ConvertFrom-Json
    if ($null -eq $parsed) { return @() }
    return @($parsed)
}

function Compute-NextTesterVersion([string]$coreVer, [object[]]$remoteReleases) {
    $maxBuild = 0
    $pattern = "^v$([regex]::Escape($coreVer))-tester\.(\d+)$"

    foreach ($rel in $remoteReleases) {
        if ($rel.tagName -match $pattern) {
            $n = [int]$Matches[1]
            if ($n -gt $maxBuild) { $maxBuild = $n }
        }
    }

    Push-Location $repoRoot
    try {
        $localTags = @(git tag -l "v$coreVer-tester.*")
        foreach ($tag in $localTags) {
            if ($tag -match $pattern) {
                $n = [int]$Matches[1]
                if ($n -gt $maxBuild) { $maxBuild = $n }
            }
        }
    } finally {
        Pop-Location
    }

    return "$coreVer-tester.$($maxBuild + 1)"
}

function Compute-TesterRetentionPlan([object[]]$remoteReleases, [string]$newTag, [int]$keepCount, [string]$manifestFilePath) {
    # Regla estricta: solo candidatos que cumplan el patrón exacto de Tester Y sean prerelease.
    # Jamás incluye Alpha ni Stable.
    $testerReleases = @($remoteReleases | Where-Object {
        $_.isPrerelease -eq $true -and $_.tagName -match $testerTagRegex
    })

    # Incluir la nueva release si aún no estaba en la lista (p. ej. en -DryRun)
    if (-not ($testerReleases | Where-Object { $_.tagName -eq $newTag })) {
        $testerReleases += [pscustomobject]@{
            tagName = $newTag
            isPrerelease = $true
            isDraft = $false
            publishedAt = (Get-Date).ToUniversalTime().ToString("o")
        }
    }

    # Ordenar por versión/número descendente
    $sorted = @($testerReleases | Sort-Object -Descending -Property @{
        Expression = {
            if ($_.tagName -match $testerTagRegex) {
                $parts = $Matches[1].Split('.')
                return ([int]$parts[0] * 1000000000L) + ([int]$parts[1] * 1000000L) + ([int]$parts[2] * 1000L) + [int]$Matches[2]
            }
            return 0L
        }
    })

    $toKeep = @($sorted | Select-Object -First $keepCount)
    $candidates = @($sorted | Select-Object -Skip $keepCount)

    # Verificar dependencias de paquetes diferenciales en el manifiesto recién generado
    $protectedVersions = New-Object System.Collections.Generic.HashSet[string]([System.StringComparer]::OrdinalIgnoreCase)
    if (-not [string]::IsNullOrWhiteSpace($manifestFilePath) -and (Test-Path $manifestFilePath)) {
        $m = Get-Content $manifestFilePath -Raw | ConvertFrom-Json
        $hasFull = @($m.Assets | Where-Object { $_.Type -eq "Full" }).Count -gt 0
        if (-not $hasFull) {
            throw "Seguridad de retención: $manifestFilePath no contiene un paquete Full válido. Retención cancelada."
        }
        foreach ($asset in $m.Assets) {
            if ($asset.Version) { [void]$protectedVersions.Add("v$($asset.Version)") }
        }
    }

    $toDelete = @()
    $skippedForDelta = @()
    foreach ($cand in $candidates) {
        if ($protectedVersions.Contains($cand.tagName)) {
            $skippedForDelta += $cand
        } else {
            $toDelete += $cand
        }
    }

    return [ordered]@{
        Keep = $toKeep
        Delete = $toDelete
        ProtectedByManifest = $skippedForDelta
    }
}

Acquire-PublishLock $lockFile
$workDir = Join-Path $env:TEMP ("Nullscent-tester-pub-" + [Guid]::NewGuid().ToString("N").Substring(0, 6))
try {
    Write-Host "=== Nullscent Tester Publisher (GitHub Releases) ===" -ForegroundColor Cyan
    if ($DryRun) { Write-Host "[DRY-RUN] Simulación local activa: no se crearán releases ni se borrarán tags remotos." -ForegroundColor Yellow }

    # 1. Pre-flight de GitHub CLI, autenticación y permisos de publicación
    $ghCmd = Get-Command gh -ErrorAction SilentlyContinue
    $ghAvailable = $null -ne $ghCmd
    $remoteReleases = @()

    if (-not $ghAvailable) {
        if (-not $DryRun) {
            throw "No se encontró GitHub CLI ('gh'). Instálalo (winget install GitHub.cli) y autentica con 'gh auth login'."
        }
        Write-Host "[DRY-RUN] 'gh' no está instalado en este equipo; se simulará la lista remota vacía." -ForegroundColor Yellow
    } else {
        gh auth status *> $null
        if ($LASTEXITCODE -ne 0) {
            if (-not $DryRun) { throw "GitHub CLI no está autenticado. Ejecuta 'gh auth login' antes de publicar." }
            Write-Host "[DRY-RUN] 'gh' no está autenticado; se omite consulta remota." -ForegroundColor Yellow
        } else {
            $canPush = (gh api "repos/$Repo" --jq ".permissions.push" 2>$null)
            if ($LASTEXITCODE -ne 0 -or $canPush -ne "true") {
                if (-not $DryRun) { throw "El token de GitHub CLI no tiene permisos de publicación (push) en $Repo." }
                Write-Host "[DRY-RUN] Sin permisos de push verificados en $Repo." -ForegroundColor Yellow
            } else {
                $remoteReleases = Get-GitHubReleasesSafe $Repo
            }
        }
    }

    # 2. Calcular versión automática sin colisiones
    if ([string]::IsNullOrWhiteSpace($BaseVersion)) {
        $BaseVersion = Get-BaseCoreVersion $csprojPath
    }
    if ([string]::IsNullOrWhiteSpace($Version)) {
        $Version = Compute-NextTesterVersion $BaseVersion $remoteReleases
    }
    $tagName = "v$Version"
    if ($tagName -notmatch $testerTagRegex) {
        throw "La versión Tester debe seguir el formato '<major>.<minor>.<patch>-tester.<N>' (recibido: '$Version')."
    }

    # Protección contra colisión de versión/tag existente (releases, drafts y tags remotos/locales de CI)
    if ($remoteReleases | Where-Object { $_.tagName -eq $tagName }) {
        throw "Colisión detectada: ya existe la release o draft remoto '$tagName' en $Repo."
    }
    Push-Location $repoRoot
    try {
        $existingLocalTag = @(git tag -l $tagName)
        if ($existingLocalTag.Count -gt 0) {
            throw "Colisión detectada: el tag local '$tagName' ya existe."
        }
        if ($ghAvailable) {
            $remoteTagMatch = @(git ls-remote --tags origin "refs/tags/$tagName" 2>$null)
            if ($remoteTagMatch.Count -gt 0) {
                throw "Colisión detectada: el tag remoto '$tagName' ya existe en origin (posible publicación paralela de CI)."
            }
        }
    } finally {
        Pop-Location
    }

    # 3. Descargar artefactos de la última release Tester (si existe) para generar deltas
    $prevDir = Join-Path $workDir "previous"
    New-Item -ItemType Directory -Force -Path $prevDir | Out-Null
    $latestTester = @($remoteReleases | Where-Object { $_.isPrerelease -eq $true -and $_.tagName -match $testerTagRegex } | Select-Object -First 1)
    if ($latestTester.Count -gt 0 -and $ghAvailable -and -not $SkipVelopack) {
        Write-Host "Descargando última build Tester ($($latestTester[0].tagName)) para generar delta..." -ForegroundColor Yellow
        gh release download $latestTester[0].tagName --repo $Repo --dir $prevDir --pattern "*.nupkg" --pattern "releases.$channelId.json" 2>$null
    }

    # 4. Invocar la fuente única de empaquetado (scripts/pack-release.ps1)
    $packOut = Join-Path $workDir "pack"
    $packParams = @{
        Version = $Version
        Channel = "Tester"
        OutputDir = $packOut
        PreviousReleasesDir = $prevDir
    }
    if ($AllowDirty) { $packParams["AllowDirty"] = $true }
    if ($SkipTests) { $packParams["SkipTests"] = $true }
    if ($SkipVelopack) { $packParams["SkipVelopack"] = $true }

    & $packScript @packParams
    if ($LASTEXITCODE -ne 0) { throw "Falló scripts/pack-release.ps1." }

    $artifactsDir = Join-Path $packOut "artifacts"
    $manifestPath = Join-Path $artifactsDir "releases.$channelId.json"
    $summaryPath = Join-Path $packOut "build-summary.json"
    $summary = Get-Content $summaryPath -Raw | ConvertFrom-Json

    # 5. Calcular plan de retención seguro
    $retention = Compute-TesterRetentionPlan $remoteReleases $tagName $KeepLast $manifestPath

    if ($DryRun) {
        Write-Host "`n=== [DRY-RUN] Plan de publicación y retención ===" -ForegroundColor Cyan
        Write-Host "Release objetivo:  $tagName (prerelease=true, repo=$Repo)"
        Write-Host "Orden de subida:   1) Paquetes binarios + SHA256SUMS.txt en draft -> 2) releases.$channelId.json -> 3) Publicar draft"
        Write-Host "Retención KeepLast=${KeepLast}:"
        Write-Host ("  Conservar:  " + (($retention.Keep | ForEach-Object { $_.tagName }) -join ", "))
        Write-Host ("  Protegidas: " + $(if ($retention.ProtectedByManifest.Count -gt 0) { ($retention.ProtectedByManifest | ForEach-Object { $_.tagName }) -join ", " } else { "(ninguna)" }))
        Write-Host ("  Eliminar:   " + $(if ($retention.Delete.Count -gt 0) { ($retention.Delete | ForEach-Object { $_.tagName }) -join ", " } else { "(ninguna)" }))
        Write-Host "`n[DRY-RUN] Completado sin cambios remotos." -ForegroundColor Green
        return
    }

    # 6. Publicación atómica en GitHub Releases (binarios primero en draft, manifiesto al final)
    $binaryAssets = @(Get-ChildItem -Path $artifactsDir -File | Where-Object { $_.Name -ne "releases.$channelId.json" } | ForEach-Object { $_.FullName })
    if (-not (Test-Path $manifestPath)) {
        throw "No se encontró el manifiesto obligatorio $manifestPath para publicar en canal Tester."
    }

    $notes = @"
Nullscent Tester Build **$Version**

- Canal: ``$channelId``
- Commit: ``$($summary.Commit)``
- Generado: $($summary.GeneratedUtc)
"@
    $notesFile = Join-Path $workDir "release-notes.md"
    [System.IO.File]::WriteAllText($notesFile, $notes, [System.Text.UTF8Encoding]::new($false))

    Write-Host "`nCreando prerelease draft '$tagName' y subiendo paquetes binarios..." -ForegroundColor Yellow
    gh release create $tagName @binaryAssets --repo $Repo --title "Nullscent $Version (Tester)" --notes-file $notesFile --prerelease --draft
    if ($LASTEXITCODE -ne 0) { throw "Falló la creación de la prerelease draft '$tagName'." }

    Write-Host "Todos los paquetes subidos; publicando manifiesto releases.$channelId.json..." -ForegroundColor Yellow
    gh release upload $tagName $manifestPath --repo $Repo --clobber
    if ($LASTEXITCODE -ne 0) { throw "Falló la subida del manifiesto releases.$channelId.json. La release permanece en draft." }

    gh release edit $tagName --repo $Repo --draft=false
    if ($LASTEXITCODE -ne 0) { throw "Falló la publicación final del draft '$tagName'." }

    # 7. Verificar artefactos publicados (tamaño > 0 y SHA-256 cuando GitHub API provea digest) antes de retener
    $publishedView = gh release view $tagName --repo $Repo --json isDraft,isPrerelease,assets | ConvertFrom-Json
    if ($publishedView.isDraft -or -not $publishedView.isPrerelease) {
        throw "Verificación post-publicación fallida: estado inesperado en '$tagName'."
    }
    $localHashes = @{}
    foreach ($a in $summary.Artifacts) { $localHashes[$a.Name] = $a.Sha256.ToLowerInvariant() }

    $publishedNames = New-Object System.Collections.Generic.List[string]
    foreach ($asset in $publishedView.assets) {
        if ($asset.size -le 0) {
            throw "Verificación post-publicación fallida: asset '$($asset.name)' tiene tamaño 0."
        }
        $publishedNames.Add($asset.name)
        if ($asset.PSObject.Properties["digest"] -and $asset.digest -match '^sha256:([0-9a-fA-F]{64})$') {
            $remoteSha = $Matches[1].ToLowerInvariant()
            if ($localHashes.ContainsKey($asset.name) -and $localHashes[$asset.name] -ne $remoteSha) {
                throw "Verificación SHA-256 fallida para '$($asset.name)': local=$($localHashes[$asset.name]) != remoto=$remoteSha"
            }
        }
    }
    if (-not ($publishedNames -contains "releases.$channelId.json")) {
        throw "Verificación post-publicación fallida: falta releases.$channelId.json."
    }
    if (-not ($publishedNames | Where-Object { $_ -like "*-full.nupkg" })) {
        throw "Verificación post-publicación fallida: falta paquete -full.nupkg."
    }
    if (-not ($publishedNames -contains "SHA256SUMS.txt")) {
        throw "Verificación post-publicación fallida: falta SHA256SUMS.txt."
    }

    # 8. Retención segura de las últimas -KeepLast builds Tester (nunca afecta Alpha ni Stable)
    foreach ($old in $retention.Delete) {
        if ($old.tagName -notmatch $testerTagRegex -or $old.isPrerelease -ne $true) {
            throw "Guardia de seguridad activada: intento bloqueado de eliminar '$($old.tagName)'."
        }
        Write-Host "Eliminando build Tester obsoleta: $($old.tagName)..." -ForegroundColor DarkYellow
        gh release delete $old.tagName --repo $Repo --yes --cleanup-tag
        if ($LASTEXITCODE -ne 0) {
            Write-Warning "No se pudo eliminar la release antigua $($old.tagName); se omite sin afectar la nueva publicación."
        }
    }

    Write-Host "`nPublicación Tester '$tagName' completada y verificada." -ForegroundColor Green
}
finally {
    if (Test-Path $lockFile) { Remove-Item -Force $lockFile -ErrorAction SilentlyContinue }
    if (Test-Path $workDir) { Remove-Item -Recurse -Force $workDir -ErrorAction SilentlyContinue }
}
