# Opens inbound Windows Firewall access for the Runtime's API (7300) and UI (7301) ports, so the instance
# started by Start-Runtime.ps1 (which binds to 0.0.0.0, not just localhost) is reachable from other devices
# on the LAN, e.g. https://<this-machine's-LAN-IP>:7301. Run this once, elevated (Run as Administrator) -
# New-NetFirewallRule requires admin rights.

$ErrorActionPreference = "Stop"

$displayName = "CryptoManager.Net Runtime (7300-7301)"

if (Get-NetFirewallRule -DisplayName $displayName -ErrorAction SilentlyContinue) {
    Write-Host "Firewall rule '$displayName' already exists - nothing to do." -ForegroundColor Yellow
} else {
    New-NetFirewallRule -DisplayName $displayName -Direction Inbound -Protocol TCP -LocalPort 7300, 7301 -Action Allow -Profile Any | Out-Null
    Write-Host "Created inbound firewall rule '$displayName' for TCP 7300/7301." -ForegroundColor Green
}
