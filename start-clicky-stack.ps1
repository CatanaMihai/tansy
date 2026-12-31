$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
$workerPath = Join-Path $repoRoot "worker"
$connectorPath = Join-Path $repoRoot "connectors\nylas-local"
$clickyProject = Join-Path $repoRoot "Clicky.Windows\Clicky.Windows.csproj"

function Start-StackWindow {
    param(
        [Parameter(Mandatory = $true)]
        [string]$Title,
        [Parameter(Mandatory = $true)]
        [string]$WorkingDirectory,
        [Parameter(Mandatory = $true)]
        [string]$Command
    )

    $escapedCommand = $Command.Replace('"', '\"')
    $psArgs = @(
        "-NoExit",
        "-Command",
        "`$Host.UI.RawUI.WindowTitle = '$Title'; Set-Location '$WorkingDirectory'; $escapedCommand"
    )

    Start-Process -FilePath "powershell.exe" -WorkingDirectory $WorkingDirectory -ArgumentList $psArgs
}

Write-Host "Starting Clicky stack..." -ForegroundColor Cyan

Start-StackWindow -Title "Clicky Connector" -WorkingDirectory $connectorPath -Command "node server.mjs"
Start-Sleep -Seconds 1

Start-StackWindow -Title "Clicky Worker" -WorkingDirectory $workerPath -Command "npx wrangler dev"
Start-Sleep -Seconds 1

Start-StackWindow -Title "Clicky App" -WorkingDirectory $repoRoot -Command "dotnet run --project `"$clickyProject`""

Write-Host "Clicky stack started in separate windows." -ForegroundColor Green
