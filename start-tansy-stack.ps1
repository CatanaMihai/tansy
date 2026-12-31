$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
$workerPath = Join-Path $repoRoot "worker"
$connectorPath = Join-Path $repoRoot "connectors\nylas-local"
$tansyProject = Join-Path $repoRoot "Tansy.Windows\Tansy.Windows.csproj"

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

Write-Host "Starting Tansy stack..." -ForegroundColor Cyan

Start-StackWindow -Title "Tansy Connector" -WorkingDirectory $connectorPath -Command "node server.mjs"
Start-Sleep -Seconds 1

Start-StackWindow -Title "Tansy Worker" -WorkingDirectory $workerPath -Command "npx wrangler dev"
Start-Sleep -Seconds 1

Start-StackWindow -Title "Tansy App" -WorkingDirectory $repoRoot -Command "dotnet run --project `"$tansyProject`""

Write-Host "Tansy stack started in separate windows." -ForegroundColor Green
