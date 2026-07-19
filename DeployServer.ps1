$ErrorActionPreference = "Stop"

$subscriptionId = "b66b70d1-73fc-4022-9a13-d63c68195e64"
$resourceGroup = "rg-cryptomanager-dev-chc"
$webAppName = "app-cryptomanager-api-dev-chc"

$root = $PSScriptRoot
$serverProj = Join-Path $root "CryptoManager.Net.Server\CryptoManager.Net\CryptoManager.Net.csproj"
$publishDir = Join-Path $root "artifacts\server"
$zipPath = Join-Path $root "artifacts\server.zip"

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
