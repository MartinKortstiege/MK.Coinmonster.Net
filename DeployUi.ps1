$ErrorActionPreference = "Stop"

$subscriptionId = "b66b70d1-73fc-4022-9a13-d63c68195e64"
$resourceGroup = "rg-cryptomanager-dev-chc"
$webAppName = "app-cryptomanager-ui-dev-chc"

$root = $PSScriptRoot
# Forward slashes - see DeployServer.ps1 for why (must also run on Linux GitHub Actions runners).
$uiProj = Join-Path $root "CryptoManager.Net.UI/CryptoManager.Net.UI.csproj"
$publishDir = Join-Path $root "artifacts/ui"
$zipPath = Join-Path $root "artifacts/ui.zip"

if (-not (Test-Path $uiProj)) { Write-Error "UI project not found: $uiProj"; exit 1 }

Write-Host "Setting subscription ($subscriptionId)..." -ForegroundColor Cyan
az account set --subscription $subscriptionId

Write-Host "Publishing $uiProj (Release)..." -ForegroundColor Cyan
dotnet publish $uiProj -c Release -o $publishDir

Write-Host "Zipping publish output to $zipPath..." -ForegroundColor Cyan
Compress-Archive -Path (Join-Path $publishDir "*") -DestinationPath $zipPath -Force

Write-Host "Deploying to $webAppName..." -ForegroundColor Cyan
az webapp deploy --resource-group $resourceGroup --name $webAppName --src-path $zipPath --type zip

Write-Host "Done. https://$webAppName.azurewebsites.net" -ForegroundColor Green
