<#
.SYNOPSIS
  Builds the Windows installer: dist\FrankensteinEngine-Setup-<version>.exe. The version comes from Directory.Build.props.
.DESCRIPTION
  Needs the .NET 10 SDK and Inno Setup 6.6 or newer (https://jrsoftware.org/isinfo.php, or: winget install JRSoftware.InnoSetup).
  The installed editor brings its own .NET, so players of the installer need nothing else.
.EXAMPLE
  powershell -NoProfile -ExecutionPolicy Bypass -File tools/build-installer.ps1
#>
param([string]$InnoCompiler = "")
$ErrorActionPreference = "Stop"
$repo = Split-Path -Parent $PSScriptRoot
if (-not $env:DOTNET_ROOT -and (Test-Path "$env:USERPROFILE\.dotnet\dotnet.exe")) { $env:DOTNET_ROOT = "$env:USERPROFILE\.dotnet" }
if ($env:DOTNET_ROOT) { $env:PATH = "$env:DOTNET_ROOT;$env:PATH" }

if (-not $InnoCompiler) {
    $InnoCompiler = @("$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe", "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe") |
        Where-Object { Test-Path $_ } | Select-Object -First 1
}
if (-not $InnoCompiler -or -not (Test-Path $InnoCompiler)) { throw "Inno Setup 6 was not found. Install it with: winget install JRSoftware.InnoSetup" }

$version = ([xml](Get-Content "$repo\Directory.Build.props" -Raw)).Project.PropertyGroup.Version
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw "Directory.Build.props has no version like 1.2.3 (found '$version')." }

$stage = Join-Path ([IO.Path]::GetTempPath()) "frankenstein-installer"
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
New-Item -ItemType Directory $stage | Out-Null

"Publishing version $version..."
# Debug symbols would put the folder names of the computer that builds this, and so its user name, in the program files.
& dotnet publish "$repo\src\Editor\Tessera.Editor" -c Release -r win-x64 --self-contained true -p:DebugType=none -p:DebugSymbols=false -o "$stage\app" -nologo -v q
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed." }

# Documentation and samples: only files known to git, so local builds and caches inside the samples stay out.
$files = & git -C $repo -c core.quotepath=off ls-files -- docs examples README.md CHANGELOG.md KNOWN_ISSUES.md
if ($LASTEXITCODE -ne 0 -or -not $files) { throw "git could not list the documentation and samples." }
foreach ($file in $files) {
    $target = Join-Path $stage $file
    New-Item -ItemType Directory -Force (Split-Path $target) | Out-Null
    Copy-Item -LiteralPath (Join-Path $repo $file) $target
}

"Building the installer..."
& $InnoCompiler /Qp "/DAppVersion=$version" "/DStageDir=$stage" "/O$repo\dist" "$repo\installer\FrankensteinEngine.iss"
if ($LASTEXITCODE -ne 0) { throw "Inno Setup failed." }
Remove-Item $stage -Recurse -Force

$setup = Get-Item "$repo\dist\FrankensteinEngine-Setup-$version.exe"
"{0}  ({1:N1} MB)" -f $setup.FullName, ($setup.Length / 1MB)
"SHA256 " + (Get-FileHash $setup.FullName).Hash
