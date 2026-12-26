<#
.SYNOPSIS
    Pruebas automatizadas y reproducibles para la lógica de retención y numeración de scripts/publish-tester.ps1.
#>
[CmdletBinding()]
param()

$ErrorActionPreference = "Stop"
$publishScriptPath = Join-Path $PSScriptRoot "publish-tester.ps1"
$src = Get-Content $publishScriptPath -Raw
$testerTagRegex = '^v(\d+\.\d+\.\d+)-tester\.(\d+)$'

$fnStart = $src.IndexOf("function Compute-TesterRetentionPlan")
$fnEnd = $src.LastIndexOf("Acquire-PublishLock")
if ($fnStart -lt 0 -or $fnEnd -le $fnStart) {
    throw "No se pudo extraer Compute-TesterRetentionPlan de $publishScriptPath"
}
Invoke-Expression $src.Substring($fnStart, $fnEnd - $fnStart)

function Assert-True([bool]$condition, [string]$message) {
    if (-not $condition) { throw "ASSERT FAILED: $message" }
}

$tmpDir = Join-Path $env:TEMP ("nullscent-retention-tests-" + [Guid]::NewGuid().ToString("N").Substring(0, 6))
New-Item -ItemType Directory -Force -Path $tmpDir | Out-Null

try {
    # Caso 1: 8 builds Tester mezcladas con Stable y Alpha + dependencia delta en v0.1.3-tester.2
    $m1 = Join-Path $tmpDir "manifest-1.json"
    @{
        Assets = @(
            @{ Version = "0.1.3-tester.8"; Type = "Full"; FileName = "Nullscent-0.1.3-tester.8-full.nupkg" },
            @{ Version = "0.1.3-tester.2"; Type = "Delta"; FileName = "Nullscent-0.1.3-tester.2-delta.nupkg" }
        )
    } | ConvertTo-Json -Depth 4 | Set-Content -Path $m1 -Encoding UTF8

    $mixedReleases = @(
        [pscustomobject]@{ tagName = "v1.0.0"; isPrerelease = $false },
        [pscustomobject]@{ tagName = "v0.1.2-alpha"; isPrerelease = $true },
        [pscustomobject]@{ tagName = "v0.1.3-alpha"; isPrerelease = $true },
        [pscustomobject]@{ tagName = "v0.1.3-tester.1"; isPrerelease = $true },
        [pscustomobject]@{ tagName = "v0.1.3-tester.2"; isPrerelease = $true },
        [pscustomobject]@{ tagName = "v0.1.3-tester.3"; isPrerelease = $true },
        [pscustomobject]@{ tagName = "v0.1.3-tester.4"; isPrerelease = $true },
        [pscustomobject]@{ tagName = "v0.1.3-tester.5"; isPrerelease = $true },
        [pscustomobject]@{ tagName = "v0.1.3-tester.6"; isPrerelease = $true },
        [pscustomobject]@{ tagName = "v0.1.3-tester.7"; isPrerelease = $true }
    )

    $plan1 = Compute-TesterRetentionPlan $mixedReleases "v0.1.3-tester.8" 5 $m1
    $keep1 = @($plan1.Keep | ForEach-Object { $_.tagName })
    $prot1 = @($plan1.ProtectedByManifest | ForEach-Object { $_.tagName })
    $del1  = @($plan1.Delete | ForEach-Object { $_.tagName })

    Assert-True ($keep1.Count -eq 5 -and $keep1[0] -eq "v0.1.3-tester.8" -and $keep1[4] -eq "v0.1.3-tester.4") "Conserva las 5 builds Tester más recientes"
    Assert-True ($prot1 -contains "v0.1.3-tester.2") "Protege versión referenciada por manifiesto activo"
    Assert-True (($del1 -join ",") -eq "v0.1.3-tester.3,v0.1.3-tester.1") "Solo elimina builds Tester obsoletas no protegidas"
    Assert-True (-not ($del1 -contains "v1.0.0" -or $del1 -contains "v0.1.2-alpha" -or $del1 -contains "v0.1.3-alpha")) "Nunca incluye Stable ni Alpha en eliminación"

    # Caso 2: Manifiesto corrupto sin paquete Full debe abortar retención por seguridad
    $m2 = Join-Path $tmpDir "manifest-no-full.json"
    @{
        Assets = @(
            @{ Version = "0.1.3-tester.8"; Type = "Delta"; FileName = "Nullscent-0.1.3-tester.8-delta.nupkg" }
        )
    } | ConvertTo-Json -Depth 4 | Set-Content -Path $m2 -Encoding UTF8

    $aborted = $false
    try {
        [void](Compute-TesterRetentionPlan $mixedReleases "v0.1.3-tester.8" 5 $m2)
    } catch {
        $aborted = $true
    }
    Assert-True $aborted "Retención aborta si el manifiesto no contiene ningún paquete Full válido"

    # Caso 3: Una release con formato tester marcada como NO prerelease no se elimina
    $nonPre = @([pscustomobject]@{ tagName = "v0.1.3-tester.1"; isPrerelease = $false })
    $plan3 = Compute-TesterRetentionPlan $nonPre "v0.1.3-tester.2" 1 $m1
    Assert-True ($plan3.Delete.Count -eq 0) "Nunca elimina releases no-prerelease"

    Write-Host "[RetentionTests] 3/3 deterministic retention safety suites passed." -ForegroundColor Green
}
finally {
    if (Test-Path $tmpDir) { Remove-Item -Recurse -Force $tmpDir -ErrorAction SilentlyContinue }
}
