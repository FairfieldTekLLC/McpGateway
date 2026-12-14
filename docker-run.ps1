param([switch]$NoCache)
Set-Location $PSScriptRoot
$args = @('compose', 'build')
if ($NoCache) { $args += '--no-cache' }
docker @args
docker compose up -d
Write-Host 'MCP Gateway running at http://localhost:8080'
