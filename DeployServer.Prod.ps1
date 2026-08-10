$ErrorActionPreference = "Stop"

$subscriptionId = "8f76793e-56ad-4e01-ae9b-819be7464c38"
$resourceGroup = "rg-cryptomanager-prod-chc"
$webAppName = "app-cryptomanager-api-prod-chc"

$root = $PSScriptRoot
# Forward slashes (not backslashes) so this script runs unchanged on both Windows (manual/local use) and
# Linux GitHub Actions runners (CI/CD deploy job) - PowerShell/.NET path APIs accept '/' on both platforms,
# but a literal '\' is only a valid separator on Windows and gets treated as part of the filename on Linux.
$serverProj = Join-Path $root "CryptoManager.Net.Server/CryptoManager.Net/CryptoManager.Net.csproj"
$publishDir = Join-Path $root "artifacts/server"
$zipPath = Join-Path $root "artifacts/server.zip"

if (-not (Test-Path $serverProj)) { Write-Error "Server project not found: $serverProj"; exit 1 }

Write-Host "Setting subscription ($subscriptionId)..." -ForegroundColor Cyan
az account set --subscription $subscriptionId

Write-Host "Publishing $serverProj (Release)..." -ForegroundColor Cyan
dotnet publish $serverProj -c Release -o $publishDir

Write-Host "Zipping publish output to $zipPath..." -ForegroundColor Cyan
Compress-Archive -Path (Join-Path $publishDir "*") -DestinationPath $zipPath -Force

Write-Host "Deploying to $webAppName..." -ForegroundColor Cyan
az webapp deploy --resource-group $resourceGroup --name $webAppName --src-path $zipPath --type zip

Write-Host "Done. https://$webAppName.azurewebsites.net" -ForegroundColor Green
