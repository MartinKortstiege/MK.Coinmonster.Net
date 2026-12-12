<#
.SYNOPSIS
    Copies the recorded TradingView session into the CryptoManager server's user secrets.

.DESCRIPTION
    The Playwright recorder (CryptoSeeker.Net/source/tests/Mko.CryptoSeeker.PlaywrightTests/TradingView)
    writes the captured auth token and session cookies to
    %LOCALAPPDATA%\CryptoSeeker\tradingview-auth.json. This script moves them into the server's user
    secrets, which is where the TradingView bridge reads them from.

    TradingView sessions expire, and a stale token shows up as "no access" on every invite-only script -
    so this needs re-running after each fresh recording. Credentials never go into appsettings.json,
    because that file is in git.

    See doc/TradingView-Indikatoren-POC-Plan.md.

.EXAMPLE
    .\tools\Set-TradingViewSecrets.ps1

.EXAMPLE
    .\tools\Set-TradingViewSecrets.ps1 -AuthFile D:\backup\tradingview-auth.json
#>
[CmdletBinding()]
param(
    # The recorder's output file.
    [string]$AuthFile = (Join-Path $env:LOCALAPPDATA 'CryptoSeeker\tradingview-auth.json'),

    # The project whose user secrets receive the credentials.
    [string]$Project = (Join-Path $PSScriptRoot '..\CryptoManager.Net.Server\CryptoManager.Net\CryptoManager.Net.csproj')
)

$ErrorActionPreference = 'Stop'

if (-not (Test-Path $AuthFile)) {
    throw "No recorded session at '$AuthFile'. Run the Playwright recorder first: " +
          '$env:TV_RECORD="1"; dotnet test --filter "FullyQualifiedName~Record_ChartSession"'
}

$auth = Get-Content $AuthFile -Raw | ConvertFrom-Json

if ([string]::IsNullOrWhiteSpace($auth.authToken)) {
    throw "The recorded session has no auth token - the recorder ran without being logged in."
}

# The bridge wants the cookies as a ready-made Cookie header.
$cookieHeader = ($auth.cookies.PSObject.Properties | ForEach-Object { "$($_.Name)=$($_.Value)" }) -join '; '

if ([string]::IsNullOrWhiteSpace($cookieHeader)) {
    throw "The recorded session has no cookies - invite-only scripts will not be reachable."
}

dotnet user-secrets --project $Project set 'TradingView:AuthToken'    $auth.authToken  | Out-Null
dotnet user-secrets --project $Project set 'TradingView:CookieHeader' $cookieHeader    | Out-Null

$age = (Get-Date).ToUniversalTime() - [datetime]$auth.capturedUtc

Write-Host 'TradingView credentials written to the server user secrets.'
Write-Host ("  Recorded : {0:yyyy-MM-dd HH:mm} UTC ({1:N1} days ago)" -f [datetime]$auth.capturedUtc, $age.TotalDays)
Write-Host ("  Token    : {0}... ({1} characters)" -f $auth.authToken.Substring(0, 8), $auth.authToken.Length)
Write-Host ("  Cookies  : {0}" -f (($auth.cookies.PSObject.Properties | ForEach-Object { $_.Name }) -join ', '))
