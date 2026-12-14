param([switch]$Client, [switch]$Start, [switch]$Llm, [switch]$E2e, [switch]$All, [switch]$NoBuild)
# Stop the local test server (port 5199), build, and optionally start it again / run the test suites.
#   -Client  also build the Angular client      -Start  start the server (fresh database)
#   -E2e     start + npm run e2e                  -All    e2e, persistence, then the language-model suite
#   -Llm     give the server the OpenRouter key from the Windows user environment (never printed)
#   -NoBuild skip the builds
# The server's database, logs and pid live in $env:MGX_WORK (default <temp>\mgx-work).
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$work = if ($env:MGX_WORK) { $env:MGX_WORK } else { Join-Path $env:TEMP 'mgx-work' }
New-Item -ItemType Directory -Force $work | Out-Null
$pidFile = Join-Path $work 'server.pid'
function Stop-Server { if (Test-Path $pidFile) { Stop-Process -Id (Get-Content $pidFile) -Force -ErrorAction SilentlyContinue; Remove-Item $pidFile; Start-Sleep -Milliseconds 900 } }
function Start-Server {
  Remove-Item (Join-Path $work 'e2e.db*') -Force -ErrorAction SilentlyContinue
  $env:ASPNETCORE_ENVIRONMENT = 'Production'
  $env:ConnectionStrings__DefaultConnection = 'Data Source=' + (Join-Path $work 'e2e.db')
  $env:OPENROUTER_API_KEY = if ($Llm) { [Environment]::GetEnvironmentVariable('OPENROUTER_API_KEY', 'User') } else { '' }
  $p = Start-Process dotnet -ArgumentList 'bin\Debug\net11.0\MG.Server.dll','--urls','http://127.0.0.1:5199' -WorkingDirectory $repo -PassThru -WindowStyle Hidden -RedirectStandardOutput (Join-Path $work 'server.log') -RedirectStandardError (Join-Path $work 'server.err')
  $p.Id | Set-Content $pidFile
  Start-Sleep -Seconds 4
  try { 'server ' + (Invoke-WebRequest 'http://127.0.0.1:5199/api/Game/GameTypes' -UseBasicParsing).StatusCode } catch { 'server not up' }
}
function Lines($x, $pattern) { $x | Select-String $pattern | ForEach-Object { $l = $_.Line; $l.Substring(0, [Math]::Min(250, $l.Length)) } }
Stop-Server
Set-Location $repo
if (-not $NoBuild) {
  $o = dotnet build MG.Server.csproj -nologo -v q 2>&1
  Lines $o ' error ' | Select-Object -Unique -First 12
  ($o | Select-String 'Warning\(s\)|Error\(s\)' | ForEach-Object { $_.Line.Trim() }) -join ' / '
  if ($Client) { Set-Location Client; $c = npx ng build 2>&1; Lines $c 'ERROR|error TS|NG\d+' | Select-Object -First 12; Lines $c 'bundle generation'; Set-Location .. }
}
if ($Start -or $E2e -or $All) { Start-Server }
if ($E2e -or $All) { Set-Location (Join-Path $repo 'Client'); Lines (npm run e2e 2>&1) 'FAIL|passed|HARNESS|->' }
if ($All) { Lines (npm run e2e:persistence 2>&1) 'FAIL|passed|->'; Stop-Server; Lines (npm run e2e:llm 2>&1) 'FAIL|passed|->|ERROR' }
