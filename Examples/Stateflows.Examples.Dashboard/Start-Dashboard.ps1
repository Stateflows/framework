$ErrorActionPreference = 'Stop'

$root = Join-Path $PSScriptRoot '..\..'
$dashboard = Join-Path $root 'Tools\Stateflows.Tools.Dashboard\Dashboard.Svelte'
$project = Join-Path $PSScriptRoot 'Stateflows.Examples.Dashboard.csproj'

$lock = Get-Item -LiteralPath (Join-Path $dashboard 'package-lock.json')
$installed = Get-Item -LiteralPath (Join-Path $dashboard 'node_modules\.package-lock.json') -Force -ErrorAction SilentlyContinue
if (!$installed -or $installed.LastWriteTimeUtc -lt $lock.LastWriteTimeUtc) {
    npm.cmd --prefix $dashboard ci
    if ($LASTEXITCODE -ne 0) { throw "npm ci failed for $dashboard (exit $LASTEXITCODE)." }
}

$profile = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'Properties\launchSettings.json') -Raw | ConvertFrom-Json
$url = $profile.profiles.Dashboard.applicationUrl
$frontendPort = 5190
$frontendUrl = "http://127.0.0.1:$frontendPort/stateflows/inspection/"
$previousToken = $env:Stateflows__Dashboard__AccessToken
$previousFrontendPort = $env:Inspection__FrontendPort
$previousBackendUrl = $env:STATEFLOWS_INSPECTION_BACKEND_URL
$vite = $null
try {
    $env:STATEFLOWS_INSPECTION_BACKEND_URL = $url
    $vite = Start-Process -FilePath (Get-Command node.exe).Source -WorkingDirectory $dashboard `
        -ArgumentList 'node_modules\vite\bin\vite.js', '--port', $frontendPort -NoNewWindow -PassThru
    $env:STATEFLOWS_INSPECTION_BACKEND_URL = $previousBackendUrl

    $ready = $false
    for ($attempt = 0; $attempt -lt 40; $attempt++) {
        if ($vite.HasExited) { throw "Vite exited with code $($vite.ExitCode). Check port $frontendPort and the Vite output." }
        try {
            $client = Invoke-WebRequest -UseBasicParsing -Uri "${frontendUrl}@vite/client" -TimeoutSec 1
            if ($client.Content -match 'createHotContext') {
                $ready = $true
                break
            }
        } catch {
            Start-Sleep -Milliseconds 250
        }
    }
    if (!$ready) { throw "Vite did not start at $frontendUrl." }

    $env:Stateflows__Dashboard__AccessToken = [guid]::NewGuid().ToString('N')
    $env:Inspection__FrontendPort = $frontendPort
    Write-Host "Review desk: $url"
    Write-Host "Dashboard:   $frontendUrl (frontend hot reload)"
    Write-Host "Local access token: $env:Stateflows__Dashboard__AccessToken"
    Write-Host 'Press Ctrl+C to stop the example.'

    dotnet run --project $project --launch-profile Dashboard -p:GeneratePackageOnBuild=false
    if ($LASTEXITCODE -ne 0) { throw "Dashboard example exited with code $LASTEXITCODE." }
} finally {
    if ($vite -and !$vite.HasExited) { Stop-Process -Id $vite.Id }
    $env:Stateflows__Dashboard__AccessToken = $previousToken
    $env:Inspection__FrontendPort = $previousFrontendPort
    $env:STATEFLOWS_INSPECTION_BACKEND_URL = $previousBackendUrl
}
