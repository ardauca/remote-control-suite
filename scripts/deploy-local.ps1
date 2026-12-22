param(
    [switch]$SkipBuild,
    [int]$Port = 52520,
    [int]$HealthTimeoutSeconds = 15
)

$ErrorActionPreference = 'Stop'

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$clientPath = Join-Path $repoRoot 'client'
$projectPath = Join-Path $repoRoot 'server\RemoteAgent\RemoteAgent.csproj'
$publishDir = Join-Path $repoRoot 'publish'
$exePath = Join-Path $publishDir 'RemoteAgent.exe'

# 1. Detect installed .NET SDK without modifying RemoteAgent.csproj
$installedSdks = & dotnet --list-sdks
if ($LASTEXITCODE -ne 0 -or -not $installedSdks) {
    throw 'Could not detect any installed .NET SDK via `dotnet --list-sdks`.'
}

$maxSdk = [version]'0.0.0'
$hasNet10 = $false
$hasNet9 = $false
foreach ($line in $installedSdks) {
    if ($line -match '^(\d+\.\d+\.\d+)') {
        $ver = [version]$Matches[1]
        if ($ver -gt $maxSdk) {
            $maxSdk = $ver
        }
        if ($ver -ge [version]'10.0.100') {
            $hasNet10 = $true
        } elseif ($ver -ge [version]'9.0.0') {
            $hasNet9 = $true
        }
    }
}

$tfmArgs = @()
if ($hasNet10) {
    Write-Host "[deploy] Using .NET 10 SDK (default TargetFramework net10.0-windows10.0.19041.0)." -ForegroundColor Cyan
} elseif ($hasNet9) {
    $tfmArgs = @('-p:TargetFramework=net9.0-windows10.0.19041.0')
    Write-Host "[deploy] Using .NET 9 SDK override ($maxSdk -> net9.0-windows10.0.19041.0); RemoteAgent.csproj untouched." -ForegroundColor Yellow
} else {
    throw ".NET 9 or .NET 10 SDK is required. Highest detected SDK: $maxSdk"
}

# 2. Build client + server (unless -SkipBuild)
if (-not $SkipBuild) {
    Write-Host '[deploy] Building React client...' -ForegroundColor Cyan
    Push-Location $clientPath
    try {
        if (-not (Test-Path -LiteralPath (Join-Path $clientPath 'node_modules'))) {
            Write-Host '[deploy] Installing client dependencies (npm ci)...' -ForegroundColor Yellow
            npm ci
            if ($LASTEXITCODE -ne 0) {
                throw "npm ci failed with exit code $LASTEXITCODE"
            }
        }

        npx tsc --noEmit
        if ($LASTEXITCODE -ne 0) {
            throw "TypeScript check (tsc --noEmit) failed with exit code $LASTEXITCODE"
        }

        npm run build
        if ($LASTEXITCODE -ne 0) {
            throw "Client build (npm run build) failed with exit code $LASTEXITCODE"
        }
    }
    finally {
        Pop-Location
    }

    Write-Host '[deploy] Restoring and building RemoteAgent (Release)...' -ForegroundColor Cyan
    dotnet restore $projectPath @tfmArgs
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet restore failed with exit code $LASTEXITCODE"
    }

    dotnet build $projectPath -c Release @tfmArgs --no-restore
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet build failed with exit code $LASTEXITCODE"
    }
} else {
    Write-Host '[deploy] -SkipBuild specified: skipping client/server build.' -ForegroundColor Yellow
}

# 3. Stop any running RemoteAgent instance cleanly
$running = Get-Process -Name 'RemoteAgent' -ErrorAction SilentlyContinue
if ($running) {
    Write-Host "[deploy] Stopping running RemoteAgent process(es): $($running.Id -join ', ')" -ForegroundColor Cyan
    $running | Stop-Process -Force -ErrorAction SilentlyContinue
    $deadline = (Get-Date).AddSeconds(6)
    while ((Get-Process -Name 'RemoteAgent' -ErrorAction SilentlyContinue) -and ((Get-Date) -lt $deadline)) {
        Start-Sleep -Milliseconds 250
    }
}

# 4. Publish to publish/ (unless -SkipBuild and binary already exists)
if ((-not $SkipBuild) -or (-not (Test-Path -LiteralPath $exePath))) {
    Write-Host "[deploy] Publishing Release build to $publishDir..." -ForegroundColor Cyan
    dotnet publish $projectPath -c Release @tfmArgs --no-restore -o $publishDir
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish failed with exit code $LASTEXITCODE"
    }
}

if (-not (Test-Path -LiteralPath $exePath)) {
    throw "Expected executable not found: $exePath"
}

# 5. Launch RemoteAgent persistently via CIM (survives shell exit)
Write-Host "[deploy] Launching `"$exePath`" --tray persistently..." -ForegroundColor Cyan
$cimResult = Invoke-CimMethod -ClassName Win32_Process -MethodName Create -Arguments @{
    CommandLine      = "`"$exePath`" --tray"
    CurrentDirectory = $publishDir
}
if ($cimResult.ReturnValue -ne 0) {
    throw "Failed to launch RemoteAgent via Win32_Process.Create (ReturnValue=$($cimResult.ReturnValue))."
}
$agentPid = $cimResult.ProcessId
Write-Host "[deploy] Started RemoteAgent PID=$agentPid" -ForegroundColor Green

# 6. Poll localhost /api/health
$localHealthUrl = "http://127.0.0.1:$Port/api/health"
$health = $null
$healthDeadline = (Get-Date).AddSeconds($HealthTimeoutSeconds)
while ((Get-Date) -lt $healthDeadline) {
    try {
        $health = Invoke-RestMethod -Uri $localHealthUrl -TimeoutSec 2 -ErrorAction Stop
        if ($health -and $health.status -eq 'ok') {
            break
        }
    }
    catch {
        Start-Sleep -Milliseconds 400
    }
}

if (-not $health -or $health.status -ne 'ok') {
    throw "RemoteAgent did not respond healthy at $localHealthUrl within $HealthTimeoutSeconds seconds."
}

# 7. Probe permanent .local mDNS URL
$mdnsHealthOk = $false
$mdnsHealthUrl = $null
if ($health.mdnsHost) {
    $mdnsHealthUrl = "http://$($health.mdnsHost):$Port/api/health"
    try {
        $mdnsHealth = Invoke-RestMethod -Uri $mdnsHealthUrl -TimeoutSec 4 -ErrorAction Stop
        $mdnsHealthOk = ($mdnsHealth -and $mdnsHealth.status -eq 'ok')
    }
    catch {
        $mdnsHealthOk = $false
    }
}

$logDir = Join-Path $env:LOCALAPPDATA 'RemoteControlSuite\logs'
Write-Host ''
Write-Host '=== Remote Control Suite Deploy Summary ===' -ForegroundColor Green
Write-Host "  PID            : $agentPid"
Write-Host "  Version        : $($health.version)"
Write-Host "  Local Health   : OK ($localHealthUrl)"
Write-Host "  Permanent URL  : $($health.permanentUrl) (mDNS health: $(if ($mdnsHealthOk) { 'OK' } else { 'pending/unreachable' }))"
Write-Host "  Tailscale URL  : $(if ($health.remoteUrl) { $health.remoteUrl } else { 'not detected' })"
Write-Host "  WoL MAC        : $(if ($health.macAddress) { $health.macAddress } else { 'unavailable' })"
Write-Host "  Logs           : $logDir"
Write-Host '===========================================' -ForegroundColor Green
