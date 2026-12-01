[CmdletBinding()]
param(
    [ValidateRange(1, 65535)][int] $Port = 5128,
    [string] $DataDirectory,
    [switch] $RestoreFrontend
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$frontend = Join-Path $PSScriptRoot 'frontend'
$project = Join-Path $PSScriptRoot 'backend/AgentBoard.Rebuild.csproj'
$buildDirectory = Join-Path $repoRoot 'tmp/agentboard-rebuild-build'
if (-not $DataDirectory) { $DataDirectory = Join-Path $repoRoot 'tmp/agentboard-rebuild' }
$DataDirectory = [IO.Path]::GetFullPath($DataDirectory)
$npm = (Get-Command npm.cmd -CommandType Application -ErrorAction Stop).Source

Push-Location $frontend
try {
    $lockHash = (Get-FileHash -Algorithm SHA256 -LiteralPath 'package-lock.json').Hash
    $marker = Join-Path $buildDirectory 'frontend-lock.sha256'
    $needsDependencies = $RestoreFrontend -or -not (Test-Path -LiteralPath 'node_modules/.bin/vite.cmd') -or
        -not (Test-Path -LiteralPath $marker) -or (Get-Content -Raw -LiteralPath $marker).Trim() -ne $lockHash
    if ($needsDependencies) {
        & $npm ci --no-fund --no-audit
        if ($LASTEXITCODE -ne 0) { throw "npm ci failed ($LASTEXITCODE)." }
        New-Item -ItemType Directory -Path $buildDirectory -Force | Out-Null
        Set-Content -LiteralPath $marker -Value $lockHash -Encoding ascii
    }
    & $npm run build
    if ($LASTEXITCODE -ne 0) { throw "Vue build failed ($LASTEXITCODE)." }
} finally {
    Pop-Location
}

Push-Location $repoRoot
try {
    & dotnet build $project --configuration Debug --artifacts-path $buildDirectory --nologo
    if ($LASTEXITCODE -ne 0) { throw ".NET build failed ($LASTEXITCODE)." }
    $serverDll = Join-Path $buildDirectory 'bin/AgentBoard.Rebuild/debug/AgentBoard.Rebuild.dll'
    $address = "http://127.0.0.1:$Port"
    Write-Host "AgentBoard $address"
    Write-Host "Data directory: $DataDirectory"
    & dotnet $serverDll --urls $address "--Rebuild:DataDirectory=$DataDirectory"
    if ($LASTEXITCODE -ne 0) { throw "Server exited with $LASTEXITCODE." }
} finally {
    Pop-Location
}
