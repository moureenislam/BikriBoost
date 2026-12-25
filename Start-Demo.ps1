param(
    [ValidateRange(1024, 65535)][int]$Port = 5071,
    # SQLite file under BikriBoost.Web/App_Data. A new name gives a fresh, fully seeded database.
    [ValidatePattern('^[\w.-]+\.db$')][string]$DatabaseFile = 'marketing-demo.db'
)
$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot
$demoDotnet = & (Join-Path $PSScriptRoot 'scripts/Resolve-DotNet.ps1')
& $demoDotnet run --project BikriBoost.Web --no-launch-profile -- --environment Development --Database:Provider=Sqlite --Demo:DatabaseFile=$DatabaseFile --urls "http://localhost:$Port"
exit $LASTEXITCODE
