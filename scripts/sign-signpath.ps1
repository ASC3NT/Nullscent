<#
.SYNOPSIS
    Etapa modular de firma de código para Nullscent (preparada para SignPath Foundation).
    Se invoca desde scripts/pack-release.ps1 mediante -SignScript sin acoplar la firma al empaquetado.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$TargetPath,
    [ValidateSet("PrePack", "PostPack")]
    [string]$Stage = "PrePack"
)

$ErrorActionPreference = "Stop"

if ($env:SIGNPATH_ENABLED -ne "true") {
    Write-Host "[SignPath] Firma desactivada (SIGNPATH_ENABLED != 'true'). Etapa $Stage omitida limpiamente."
    return
}

# Cuando SignPath Foundation esté aprobado, conectar aquí la invocación oficial de SignPath CLI / Submit-SigningRequest
# usando $env:SIGNPATH_API_TOKEN, $env:SIGNPATH_ORG_ID, $env:SIGNPATH_PROJECT_SLUG y $env:SIGNPATH_SIGNING_POLICY.
throw "SIGNPATH_ENABLED=true pero la política de SignPath aún no ha sido configurada en scripts/sign-signpath.ps1."
