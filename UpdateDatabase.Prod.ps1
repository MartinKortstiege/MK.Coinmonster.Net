[CmdletBinding()]
param(
    [string]$SqlAdminLogin = "sqladmin",
    [SecureString]$SqlAdminPassword
)

$ErrorActionPreference = "Stop"

$sqlServerFqdn = "sql-cryptomanager-prod-chc.database.windows.net"
$sqlDatabaseName = "sqldb-cryptomanager-prod-chc"

$root = $PSScriptRoot
# Forward slashes - see DeployServer.Prod.ps1 for why (must also run on Linux GitHub Actions runners).
$databaseProj = Join-Path $root "CryptoManager.Net.Server/CryptoManager.Net.Database/CryptoManager.Net.Database.csproj"
$startupProj = Join-Path $root "CryptoManager.Net.Server/CryptoManager.Net/CryptoManager.Net.csproj"

if (-not (Test-Path $databaseProj)) { Write-Error "Database project not found: $databaseProj"; exit 1 }
if (-not (Test-Path $startupProj)) { Write-Error "Startup project not found: $startupProj"; exit 1 }

if (-not $SqlAdminPassword) {
    $SqlAdminPassword = Read-Host "SQL Admin Passwort fuer $SqlAdminLogin@$sqlServerFqdn" -AsSecureString
}

$bstr = [System.Runtime.InteropServices.Marshal]::SecureStringToBSTR($SqlAdminPassword)
$plainPassword = [System.Runtime.InteropServices.Marshal]::PtrToStringAuto($bstr)
[System.Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr)

$connectionString = "Server=tcp:$sqlServerFqdn,1433;Initial Catalog=$sqlDatabaseName;User ID=$SqlAdminLogin;Password=$plainPassword;Encrypt=True;TrustServerCertificate=False;"

Write-Host "Applying EF Core migrations to $sqlDatabaseName on $sqlServerFqdn..." -ForegroundColor Cyan
dotnet ef database update --project $databaseProj --startup-project $startupProj --connection $connectionString

Write-Host "Done." -ForegroundColor Green
