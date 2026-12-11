$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot
if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) { throw 'Install .NET 10 SDK first.' }
$sdks = & dotnet --list-sdks
if ($LASTEXITCODE -ne 0 -or -not ($sdks -match '^10\.0\.')) { throw 'Install .NET 10 SDK.' }
$stage = Join-Path $PSScriptRoot 'artifacts\build'
$output = Join-Path $PSScriptRoot 'output'
if (Test-Path -LiteralPath $output) { Remove-Item -LiteralPath $output -Recurse -Force }
if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force }
& dotnet build .\Hook\LockFix.csproj -c Release -o $stage
if ($LASTEXITCODE -ne 0) { throw 'Build failed; no deployable output.' }
$dll = Join-Path $stage 'TabletMonitorLockFix.dll'
if (-not (Test-Path -LiteralPath $dll -PathType Leaf)) { throw 'Plugin DLL missing.' }
New-Item -ItemType Directory -Path $output | Out-Null
Copy-Item -LiteralPath $dll -Destination $output
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Start.bat') -Destination $output
$files = @(Get-ChildItem -LiteralPath $output -Force)
if ($files.Count -ne 2) { throw 'Unexpected deployment files.' }
$sha256 = [System.Security.Cryptography.SHA256]::Create()
$stream = $null
try {
    $stream = [System.IO.File]::OpenRead((Join-Path $output 'TabletMonitorLockFix.dll'))
    $hash = [System.BitConverter]::ToString($sha256.ComputeHash($stream)).Replace('-', '')
    Write-Host "SHA256: $hash" -ForegroundColor Cyan
} finally {
    if ($null -ne $stream) { $stream.Dispose() }
    $sha256.Dispose()
}
Write-Host 'Build complete. Copy the two output files next to the original TabletMonitor executable.'
