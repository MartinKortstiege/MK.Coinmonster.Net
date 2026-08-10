[CmdletBinding()]
param(
    [string]$SqlAdminLogin = "sqladmin",
    [SecureString]$SqlAdminPassword,
    # Skip the database migration step (e.g. when only Server/UI code changed, no new EF migration).
    [switch]$SkipDatabase,
    # Build/deploy the version already in the .csproj files as-is, without bumping it (e.g. re-deploying an
    # already-released version, or retrying a failed deploy without minting a new version number). No
    # version-bump commit is made in this mode either, since nothing changed to commit.
    [switch]$NoNewVersion
)

$ErrorActionPreference = "Stop"

$root = $PSScriptRoot
# Forward slashes - see DeployServer.ps1 for why (must also run on Linux GitHub Actions runners).
$serverProj = Join-Path $root "CryptoManager.Net.Server/CryptoManager.Net/CryptoManager.Net.csproj"
$uiProj = Join-Path $root "CryptoManager.Net.UI/CryptoManager.Net.UI.csproj"
$databaseProj = Join-Path $root "CryptoManager.Net.Server/CryptoManager.Net.Database/CryptoManager.Net.Database.csproj"
$versionedProjects = @($serverProj, $uiProj, $databaseProj)

foreach ($proj in $versionedProjects) {
    if (-not (Test-Path $proj)) { Write-Error "Project not found: $proj"; exit 1 }
}

if ($NoNewVersion) {
    # Read whatever version is already sitting in the Server .csproj - all three are always kept in sync by
    # this script's own version-bump loop below, so any one of them reflects the current release version.
    $content = Get-Content -Path $serverProj -Raw
    if ($content -notmatch '<Version>([^<]*)</Version>') { Write-Error "No <Version> tag found in $serverProj to read the current version from."; exit 1 }
    $version = $Matches[1]
    Write-Host "Building/deploying current version as-is (-NoNewVersion): $version" -ForegroundColor Cyan
}
else {
    # Component version scheme: Year.Month.Day.HourMinute (e.g. 2026.7.27.2106 = 27 Jul 2026, 21:06) - see
    # the matching comment in each .csproj. Month/day are not zero-padded (matches how it's been
    # hand-bumped so far), HourMinute always is (so e.g. 9:05 becomes "0905", not the ambiguous "905").
    $now = Get-Date
    $version = "{0}.{1}.{2}.{3:D2}{4:D2}" -f $now.Year, $now.Month, $now.Day, $now.Hour, $now.Minute

    Write-Host "Release version: $version" -ForegroundColor Cyan

    foreach ($proj in $versionedProjects) {
        Write-Host "Setting version in $proj..." -ForegroundColor Cyan
        $content = Get-Content -Path $proj -Raw
        $updated = $content -replace '<Version>[^<]*</Version>', "<Version>$version</Version>"
        $updated = $updated -replace '<AssemblyVersion>[^<]*</AssemblyVersion>', "<AssemblyVersion>$version</AssemblyVersion>"
        if ($updated -eq $content) { Write-Error "No <Version>/<AssemblyVersion> tag found/replaced in $proj - csproj structure may have changed."; exit 1 }
        Set-Content -Path $proj -Value $updated -NoNewline
    }
}

# Fail fast on a compile error here, before touching the database or any deployed environment - the actual
# publish+deploy in DeployServer.ps1/DeployUi.ps1 below builds Release again on its own, this is a cheap
# sanity gate so a broken build doesn't leave the DB migrated (or the Server deployed) ahead of a UI that
# won't build, or vice versa.
foreach ($proj in @($serverProj, $uiProj)) {
    Write-Host "Building $proj (Release)..." -ForegroundColor Cyan
    dotnet build $proj -c Release
    if ($LASTEXITCODE -ne 0) { Write-Error "Release build failed for $proj"; exit 1 }
}

if (-not $SkipDatabase) {
    Write-Host "`n=== Updating database ===" -ForegroundColor Yellow
    $updateDbArgs = @{ SqlAdminLogin = $SqlAdminLogin }
    if ($SqlAdminPassword) { $updateDbArgs.SqlAdminPassword = $SqlAdminPassword }
    & (Join-Path $root "UpdateDatabase.Runtime.ps1") @updateDbArgs
    if ($LASTEXITCODE -ne 0) { Write-Error "Database update failed"; exit 1 }
}
else {
    Write-Host "`n=== Skipping database update (-SkipDatabase) ===" -ForegroundColor Yellow
}

Write-Host "`n=== Deploying Server ===" -ForegroundColor Yellow
& (Join-Path $root "DeployServer.Runtime.ps1")
if ($LASTEXITCODE -ne 0) { Write-Error "Server deploy failed"; exit 1 }

Write-Host "`n=== Deploying UI ===" -ForegroundColor Yellow
& (Join-Path $root "DeployUi.Runtime.ps1")
if ($LASTEXITCODE -ne 0) { Write-Error "UI deploy failed"; exit 1 }

if (-not $NoNewVersion) {
    Write-Host "`n=== Committing version bump ===" -ForegroundColor Yellow
    git add $serverProj $uiProj $databaseProj
    if ($LASTEXITCODE -ne 0) { Write-Error "git add failed"; exit 1 }
    git commit -m "Release: $version"
    if ($LASTEXITCODE -ne 0) { Write-Error "git commit failed"; exit 1 }
}

Write-Host "`nRelease $version built, deployed (Server, UI$(if (-not $SkipDatabase) { ', Database' }))$(if (-not $NoNewVersion) { ', and committed' })." -ForegroundColor Green
