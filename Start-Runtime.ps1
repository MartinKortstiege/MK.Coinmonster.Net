$ErrorActionPreference = "Stop"

$runtimeRoot = "C:\dev\Privat\CryptoTools\CryptoManager-Runtime"

function ConvertTo-ArgString {
    param([string[]]$ArgList)
    ($ArgList | ForEach-Object { if ($_ -match '\s') { '"' + $_ + '"' } else { $_ } }) -join ' '
}

function Start-RuntimeProcess {
    param(
        [string]$Name,
        [string]$FilePath,
        [string[]]$ArgumentList,
        [string]$WorkingDirectory,
        [string]$PidFile,
        [hashtable]$EnvironmentVariables = @{}
    )

    if (Test-Path $PidFile) {
        $existingId = Get-Content $PidFile -ErrorAction SilentlyContinue
        if ($existingId -and (Get-Process -Id $existingId -ErrorAction SilentlyContinue)) {
            Write-Host "$Name already running (PID $existingId)." -ForegroundColor Yellow
            return
        }
    }

    # System.Diagnostics.Process directly (not Start-Process) so env vars can be scoped to just this one
    # child process via ProcessStartInfo.EnvironmentVariables - Start-Process in Windows PowerShell 5.1 has
    # no -Environment parameter and would otherwise require mutating this whole script's environment, which
    # would leak into the next Start-RuntimeProcess call below (e.g. ASPNETCORE_URLS meant for the server
    # bleeding into the UI host's own Kestrel binding).
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $FilePath
    $psi.Arguments = ConvertTo-ArgString $ArgumentList
    $psi.WorkingDirectory = $WorkingDirectory
    $psi.UseShellExecute = $false
    $psi.CreateNoWindow = $true
    foreach ($key in $EnvironmentVariables.Keys) { $psi.EnvironmentVariables[$key] = $EnvironmentVariables[$key] }

    $proc = [System.Diagnostics.Process]::Start($psi)
    Set-Content -Path $PidFile -Value $proc.Id
    Write-Host "Started $Name (PID $($proc.Id))." -ForegroundColor Green
}

$serverDir = Join-Path $runtimeRoot "server"
$uiHostDir = Join-Path $runtimeRoot "ui-host"

if (-not (Test-Path (Join-Path $serverDir "CryptoManager.Net.dll"))) { Write-Error "Server not published yet - run DeployServer.Runtime.ps1 first."; exit 1 }
if (-not (Test-Path (Join-Path $uiHostDir "CryptoManager.Net.UI.LocalHost.dll"))) { Write-Error "UI host not published yet - run DeployUi.Runtime.ps1 first."; exit 1 }

Start-RuntimeProcess -Name "Server" -FilePath "dotnet" -ArgumentList @("CryptoManager.Net.dll") -WorkingDirectory $serverDir `
    -PidFile (Join-Path $serverDir "server.pid") `
    -EnvironmentVariables @{ ASPNETCORE_ENVIRONMENT = "Runtime"; ASPNETCORE_URLS = "https://localhost:7300;http://localhost:5300" }

Start-RuntimeProcess -Name "UI" -FilePath "dotnet" -WorkingDirectory $uiHostDir `
    -ArgumentList @("CryptoManager.Net.UI.LocalHost.dll", "--urls", "https://localhost:7301;http://localhost:5301", "--WebRoot", (Join-Path $runtimeRoot "ui\wwwroot")) `
    -PidFile (Join-Path $uiHostDir "ui-host.pid")

Write-Host "API: https://localhost:7300   UI: https://localhost:7301" -ForegroundColor Green
