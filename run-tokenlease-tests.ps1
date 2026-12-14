# run-tokenlease-tests.ps1
# Builds the integration test project and runs the token lease and OAuth load tests.

$ErrorActionPreference = 'Continue'
$root = 'C:\SourceTree\McpGateway'
$testProject = Join-Path $root 'tests\HQ.MCPGateway.IntegrationTests\HQ.MCPGateway.IntegrationTests.csproj'

Set-Location $root

Write-Host '=== Build ===' -ForegroundColor Cyan
dotnet build $testProject --nologo -v minimal 2>&1 | Tee-Object -Variable buildOutput | Out-Host
$buildExit = $LASTEXITCODE

$errors = $buildOutput | Select-String -Pattern ': error '
if ($errors) {
    Write-Host "=== $($errors.Count) compiler error(s) ===" -ForegroundColor Red
    $errors | ForEach-Object { $_.Line }
}

if ($buildExit -ne 0) {
    Write-Host 'Build failed; tests were not run.' -ForegroundColor Red
    exit $buildExit
}

Write-Host '=== Test: TokenLeaseTests + OutboundAuthLoadTests ===' -ForegroundColor Cyan
dotnet test $testProject --no-build --nologo `
    --filter "FullyQualifiedName~TokenLeaseTests|FullyQualifiedName~OutboundAuthLoadTests" `
    --logger "console;verbosity=normal" 2>&1 | Out-Host
exit $LASTEXITCODE