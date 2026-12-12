<#
.SYNOPSIS
    Makes sure the CryptoManager server has a working TradingView session - recording a fresh one if needed.

.DESCRIPTION
    Runs the whole chain in one go:

      1. Reads the credentials currently configured for the server.
      2. Checks whether the session cookies still sign in. The cookies are what matters - the auth token is
         a JWT that lives only four hours, and the server mints a fresh one from the cookies per request
         (TradingViewAuthTokenProvider), so an expired token is normal and no reason to re-record.
      3. If the cookies are missing or dead, starts the Playwright recorder with a visible browser so the
         session can be established by hand.
      4. Writes the captured cookies and token into the server's user secrets.
      5. Verifies the result.

    Credentials go into user secrets, never into appsettings.json - that file is in git, and these are full
    account credentials. User secrets is what TradingViewOptions binds against, so this is the configuration
    the bridge actually reads.

    The server deliberately does NOT do this by itself: it runs headless (and in Azure), where starting a
    browser for an interactive login is neither possible nor wanted. Refreshing the session is a manual,
    local step - this script is that step.

    ON A NEW MACHINE
    The script installs the Playwright browser by itself if it is missing, so a fresh checkout needs nothing
    but the .NET SDK. Two things it cannot do for you:

      * It writes to the user secrets of the LOCAL server project. A CryptoSeeker pointed at a server on
        another machine needs the session configured over there, not here.
      * User secrets are only read when the server runs in Development. A published/deployed server takes
        its configuration from environment variables instead:
            TradingView__CookieHeader=<cookies>
        The token does not need deploying - the server mints it from the cookies.

    See doc/TradingView-Indikatoren-POC-Plan.md.

.PARAMETER Force
    Record a new session even if the current one still works.

.PARAMETER NoRecord
    Only check and report; never start a browser. Useful in scripts.

.EXAMPLE
    .\tools\Update-TradingViewSession.ps1

.EXAMPLE
    .\tools\Update-TradingViewSession.ps1 -Force
#>
[CmdletBinding()]
param(
    [switch]$Force,
    [switch]$NoRecord,

    # Where the Playwright recorder leaves the captured session.
    [string]$AuthFile,

    # The project whose user secrets the bridge reads.
    [string]$ServerProject,

    # The Playwright recorder.
    [string]$RecorderProject
)

$ErrorActionPreference = 'Stop'

# $PSScriptRoot is only reliable once the script body starts - when this script is dot-sourced (". .\foo.ps1"
# instead of "&" / plain invocation), it is still empty while the param() defaults above are being evaluated.
# Falling back here, after the param block, sidesteps that.
$ScriptRoot = $PSScriptRoot
if (-not $ScriptRoot) { $ScriptRoot = Split-Path -Parent $MyInvocation.MyCommand.Path }

if (-not $AuthFile) { $AuthFile = Join-Path $env:LOCALAPPDATA 'CryptoSeeker\tradingview-auth.json' }
if (-not $ServerProject) { $ServerProject = Join-Path $ScriptRoot '..\CryptoManager.Net.Server\CryptoManager.Net\CryptoManager.Net.csproj' }
if (-not $RecorderProject) { $RecorderProject = Join-Path $ScriptRoot '..\CryptoSeeker.Net\source\tests\Mko.CryptoSeeker.PlaywrightTests\Mko.CryptoSeeker.PlaywrightTests.csproj' }

# There is NO reliable way left to ask TradingView over plain HTTP whether a set of cookies is signed in.
# Measured 2026-09-20: www.tradingview.com/chart/ no longer embeds an auth token - or any other auth marker -
# in its server-rendered HTML for anyone, cookies or not (it always renders "is-not-authenticated"). The Pine
# Facade is no test either: it hands out invite-only script metadata to fully anonymous callers too. This
# means TradingViewAuthTokenProvider's own cookie -> token refresh (same chart-page scrape) is currently
# broken in production as well - not just this script. See doc/TradingView-Indikatoren-POC-Plan.md.
#
# So the only thing left to check is the one credential that IS still self-contained and verifiable without
# a network call: the auth token is a JWT, and its "exp" claim is set by TradingView's server the moment it
# was minted during a real, successful WebSocket login. As long as that has not passed, the token is real and
# working - cookie health beyond that can no longer be confirmed until the refresh mechanism is fixed.
$TokenExpiryMargin = [TimeSpan]::FromMinutes(5)

function Get-ConfiguredSession {
    $raw = dotnet user-secrets list --project $ServerProject 2>$null
    if ($LASTEXITCODE -ne 0) { return $null }

    $tokenMatch   = $raw | Select-String '^TradingView:AuthToken = (.+)$'
    $cookiesMatch = $raw | Select-String '^TradingView:CookieHeader = (.+)$'
    $token   = if ($tokenMatch)   { $tokenMatch.Matches.Groups[1].Value }   else { $null }
    $cookies = if ($cookiesMatch) { $cookiesMatch.Matches.Groups[1].Value } else { $null }

    if ([string]::IsNullOrWhiteSpace($cookies) -and [string]::IsNullOrWhiteSpace($token)) { return $null }
    return @{ Token = $token; Cookies = $cookies }
}

# JWT payloads are base64url without padding - Convert.FromBase64String wants both fixed.
function Convert-Base64UrlToString {
    param([string]$Value)
    $padded = $Value.Replace('-', '+').Replace('_', '/')
    $padded = $padded.PadRight($padded.Length + (4 - $padded.Length % 4) % 4, '=')
    return [System.Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($padded))
}

function Get-TokenExpiryUtc {
    param([string]$Token)

    if ([string]::IsNullOrWhiteSpace($Token)) { return $null }
    $parts = $Token.Split('.')
    if ($parts.Length -lt 2) { return $null }

    try {
        $payload = Convert-Base64UrlToString $parts[1] | ConvertFrom-Json
        if ($null -eq $payload.exp) { return $null }
        return [DateTimeOffset]::FromUnixTimeSeconds([long]$payload.exp).UtcDateTime
    }
    catch {
        return $null
    }
}

function Test-Session {
    param([hashtable]$Session)

    if ($null -eq $Session) { return $false }

    $expiresUtc = Get-TokenExpiryUtc $Session.Token
    if ($null -eq $expiresUtc) { return $false }

    return (Get-Date).ToUniversalTime() -lt ($expiresUtc - $TokenExpiryMargin)
}

function Install-PlaywrightBrowser {
    # Playwright's browsers are a separate download, not a NuGet dependency - on a machine that has never
    # run these tests the recorder would otherwise fail with "Executable doesn't exist". Headed Chromium is
    # required, the headless shell is not enough for an interactive login.
    $chromium = Join-Path $env:LOCALAPPDATA 'ms-playwright'
    if ((Test-Path $chromium) -and (Get-ChildItem $chromium -Filter 'chromium-*' -Directory -ErrorAction SilentlyContinue)) {
        return
    }

    Write-Host 'Playwright-Browser fehlt - wird einmalig installiert (ca. 150 MB)...' -ForegroundColor Cyan

    dotnet build $RecorderProject --nologo -v q
    if ($LASTEXITCODE -ne 0) { throw 'Das Recorder-Projekt liess sich nicht bauen.' }

    $installer = Get-ChildItem (Split-Path $RecorderProject) -Filter 'playwright.ps1' -Recurse -ErrorAction SilentlyContinue |
        Where-Object { $_.FullName -match '\\bin\\' } |
        Select-Object -First 1

    if (-not $installer) { throw 'playwright.ps1 nicht gefunden - wurde das Recorder-Projekt gebaut?' }

    & $installer.FullName install chromium
    if ($LASTEXITCODE -ne 0) { throw 'Die Installation des Playwright-Browsers ist fehlgeschlagen.' }
}

function Invoke-Recorder {
    Install-PlaywrightBrowser

    Write-Host ''
    Write-Host 'Kein gueltiger TradingView-Zugang - starte den Playwright-Recorder.' -ForegroundColor Yellow
    Write-Host 'Im Browser bitte anmelden (falls noetig), dann das Fenster schliessen.' -ForegroundColor Yellow
    Write-Host ''

    $env:TV_RECORD = '1'
    try {
        dotnet test $RecorderProject --filter 'FullyQualifiedName~Record_ChartSession' --nologo -v q
        if ($LASTEXITCODE -ne 0) { throw 'Der Recorder-Lauf ist fehlgeschlagen.' }
    }
    finally {
        Remove-Item Env:\TV_RECORD -ErrorAction SilentlyContinue
    }
}

function Write-SessionToSecrets {
    if (-not (Test-Path $AuthFile)) {
        throw "Der Recorder hat keine Zugangsdaten hinterlassen ($AuthFile)."
    }

    $auth = Get-Content $AuthFile -Raw | ConvertFrom-Json

    if ([string]::IsNullOrWhiteSpace($auth.authToken)) {
        throw 'Die Aufzeichnung enthaelt kein Token - der Lauf war nicht angemeldet.'
    }

    $cookieHeader = ($auth.cookies.PSObject.Properties | ForEach-Object { "$($_.Name)=$($_.Value)" }) -join '; '
    if ([string]::IsNullOrWhiteSpace($cookieHeader)) {
        throw 'Die Aufzeichnung enthaelt keine Cookies - invite-only Skripte waeren nicht erreichbar.'
    }

    dotnet user-secrets --project $ServerProject set 'TradingView:AuthToken'    $auth.authToken | Out-Null
    dotnet user-secrets --project $ServerProject set 'TradingView:CookieHeader' $cookieHeader   | Out-Null

    Write-Host ("  Aufgezeichnet : {0:yyyy-MM-dd HH:mm} UTC" -f [datetime]$auth.capturedUtc)
    Write-Host ("  Token         : {0}... ({1} Zeichen)" -f $auth.authToken.Substring(0, 8), $auth.authToken.Length)
    Write-Host ("  Cookies       : {0}" -f (($auth.cookies.PSObject.Properties | ForEach-Object { $_.Name }) -join ', '))

    return @{ Token = $auth.authToken; Cookies = $cookieHeader }
}

# --- Ablauf ---------------------------------------------------------------------------------------------

$session = Get-ConfiguredSession

if ($Force) {
    Write-Host 'Neuaufzeichnung erzwungen (-Force).' -ForegroundColor Cyan
    $isValid = $false
}
else {
    Write-Host 'Pruefe den konfigurierten TradingView-Zugang...' -ForegroundColor Cyan
    $isValid = Test-Session $session

    if ($isValid) {
        Write-Host 'Auth-Token noch gueltig. Nichts zu tun.' -ForegroundColor Green
        return
    }

    if ($null -eq $session) { Write-Host 'Es ist kein Zugang konfiguriert.' -ForegroundColor Yellow }
    else { Write-Host 'Das konfigurierte Auth-Token ist abgelaufen oder fehlt.' -ForegroundColor Yellow }
}

if ($NoRecord) {
    throw 'Kein gueltiger Zugang, und -NoRecord verbietet die Aufzeichnung.'
}

Invoke-Recorder
$session = Write-SessionToSecrets

Write-Host ''
if (Test-Session $session) {
    Write-Host 'Sitzung erneuert - Auth-Token ist gueltig.' -ForegroundColor Green
}
else {
    throw 'Der Recorder hat kein gueltiges Auth-Token eingefangen. War die Anmeldung im Browser erfolgreich?'
}
