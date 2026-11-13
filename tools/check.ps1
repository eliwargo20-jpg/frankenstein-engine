<#
.SYNOPSIS
  Builds (and optionally tests) a private copy of the repository so several people/agents can compile-check at the
  same time without fighting over bin/obj folders.
.EXAMPLE
  powershell -NoProfile -ExecutionPolicy Bypass -File tools/check.ps1 -Name physics
  powershell -NoProfile -ExecutionPolicy Bypass -File tools/check.ps1 -Name physics -Test -Filter "FullyQualifiedName~Physics"
#>
param(
    [Parameter(Mandatory = $true)][string]$Name,
    [switch]$Test,
    [string]$Filter = ""
)
$ErrorActionPreference = "Stop"
$repo = Split-Path -Parent $PSScriptRoot
$copy = Join-Path ([IO.Path]::GetTempPath()) "tessera-check\$Name"
if (-not $env:DOTNET_ROOT -and (Test-Path "$env:USERPROFILE\.dotnet\dotnet.exe")) { $env:DOTNET_ROOT = "$env:USERPROFILE\.dotnet" }
if ($env:DOTNET_ROOT) { $env:PATH = "$env:DOTNET_ROOT;$env:PATH" }

New-Item -ItemType Directory -Force $copy | Out-Null
# Mirror sources (not build output). /MIR deletes files in the copy that no longer exist in the repo.
robocopy $repo $copy /MIR /XD bin obj .git .vs .tessera Builds /NFL /NDL /NJH /NJS /NP | Out-Null
if ($LASTEXITCODE -ge 8) { throw "robocopy failed ($LASTEXITCODE)" }

Push-Location $copy
try {
    $build = dotnet build Tessera.sln -nologo -v q 2>&1
    $errors = $build | Select-String -Pattern ": error " | ForEach-Object { ($_.Line -replace [regex]::Escape($copy + "\"), "") -replace "\s*\[[^\]]+\]$", "" } | Select-Object -Unique
    if ($errors) { "BUILD FAILED:"; $errors; exit 1 }
    "BUILD OK"
    if ($Test) {
        $args = @("test", "Tessera.sln", "-nologo", "--no-build", "-v", "q")
        if ($Filter) { $args += @("--filter", $Filter) }
        $out = & dotnet @args 2>&1
        $out | Select-String -Pattern "\[FAIL\]|Passed!|Failed!|Error Message|Assert\.|Expected|Actual|   at Tessera" | ForEach-Object { $_.Line }
        if ($LASTEXITCODE -ne 0) { exit 1 }
    }
} finally { Pop-Location }
