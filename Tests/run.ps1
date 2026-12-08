# Runs one of the game's isolated tests: .\run.ps1 loco-views
# Builds the game (Highball/bin/Agent) and the tests beside it, then runs the test with the game's own runtime files. What it saw (its
# screenshots and result.txt) goes in Tests/Results/<test>/.
param([Parameter(Mandatory = $true)][string]$Test)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$game = Join-Path $root 'Highball/bin/Agent'
dotnet build (Join-Path $root 'Highball/Highball.csproj') -c Release -p:OutputPath=bin/Agent/ -v q -nologo
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
dotnet build (Join-Path $PSScriptRoot 'Highball.Tests/Highball.Tests.csproj') -c Release -v q -nologo
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
dotnet exec --depsfile (Join-Path $game 'Highball.deps.json') --runtimeconfig (Join-Path $game 'Highball.runtimeconfig.json') (Join-Path $game 'Highball.Tests.dll') $Test
exit $LASTEXITCODE
