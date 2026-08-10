$ErrorActionPreference = "Stop"

$runtimeRoot = "C:\dev\Privat\CryptoTools\CryptoManager-Runtime"

function Stop-RuntimeProcess {
    param([string]$Name, [string]$PidFile)

    if (-not (Test-Path $PidFile)) { Write-Host "${Name}: no pid file, nothing to stop." -ForegroundColor Yellow; return }

    $processId = Get-Content $PidFile -ErrorAction SilentlyContinue
    if ($processId -and (Get-Process -Id $processId -ErrorAction SilentlyContinue)) {
        Stop-Process -Id $processId -Force
        Write-Host "Stopped $Name (PID $processId)." -ForegroundColor Cyan
    } else {
        Write-Host "${Name}: not running." -ForegroundColor Yellow
    }
    Remove-Item $PidFile -Force -ErrorAction SilentlyContinue
}

Stop-RuntimeProcess -Name "Server" -PidFile (Join-Path $runtimeRoot "server\server.pid")
Stop-RuntimeProcess -Name "UI" -PidFile (Join-Path $runtimeRoot "ui-host\ui-host.pid")

Write-Host "Done." -ForegroundColor Green
