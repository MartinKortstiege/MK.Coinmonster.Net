$ErrorActionPreference = "Stop"

# Integrated Security (Windows auth) against the local default SQL Server instance - no password prompt
# needed, unlike UpdateDatabase.ps1/.Prod.ps1 which target Azure SQL with a SQL login.
$connectionString = "Data Source=.;Initial Catalog=CryptoManager-Runtime;Integrated Security=True;TrustServerCertificate=True"

$root = $PSScriptRoot
$databaseProj = Join-Path $root "CryptoManager.Net.Server/CryptoManager.Net.Database/CryptoManager.Net.Database.csproj"
$startupProj = Join-Path $root "CryptoManager.Net.Server/CryptoManager.Net/CryptoManager.Net.csproj"

if (-not (Test-Path $databaseProj)) { Write-Error "Database project not found: $databaseProj"; exit 1 }
if (-not (Test-Path $startupProj)) { Write-Error "Startup project not found: $startupProj"; exit 1 }

Write-Host "Applying EF Core migrations to CryptoManager-Runtime on localhost..." -ForegroundColor Cyan
dotnet ef database update --project $databaseProj --startup-project $startupProj --connection $connectionString

Write-Host "Done." -ForegroundColor Green
