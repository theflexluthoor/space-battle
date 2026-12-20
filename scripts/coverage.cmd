@echo off
setlocal EnableExtensions EnableDelayedExpansion

for %%I in ("%~dp0..") do set "REPO_ROOT=%%~fI"
set "COVERAGE_DIR=%REPO_ROOT%\coverage"
set "MERGED_FILE=%COVERAGE_DIR%\coverage.json"
set "NO_BUILD_FLAG="
if "%COVERAGE_NO_BUILD%"=="1" set "NO_BUILD_FLAG=--no-build"

if "%~1"=="" goto :run_all
if /I "%~1"=="-h" goto :usage
if /I "%~1"=="--help" goto :usage
if "%~1"=="/?" goto :usage

set "RAW_MODULE=%~1"
set "NORMALIZED=%RAW_MODULE%"
if /I "!NORMALIZED:~0,12!"=="SpaceBattle." set "NORMALIZED=!NORMALIZED:~12!"
if /I "!NORMALIZED:~-6!"==".Tests" set "NORMALIZED=!NORMALIZED:~0,-6!"

set "MODULE_NAME="
set "TEST_PROJECT="
for /D %%D in ("%REPO_ROOT%\tests\SpaceBattle.*.Tests") do (
    set "DIR_NAME=%%~nxD"
    if exist "%REPO_ROOT%\tests\!DIR_NAME!\!DIR_NAME!.csproj" (
        set "SHORT_NAME=!DIR_NAME:~12!"
        set "SHORT_NAME=!SHORT_NAME:~0,-6!"
        if /I "!SHORT_NAME!"=="!NORMALIZED!" (
            set "MODULE_NAME=!SHORT_NAME!"
            set "TEST_PROJECT=tests\!DIR_NAME!\!DIR_NAME!.csproj"
        )
    )
)

if not defined TEST_PROJECT (
    echo [ERROR] Unknown module: "%RAW_MODULE%" 1>&2
    echo. 1>&2
    goto :usage_error
)

pushd "%REPO_ROOT%" >nul
if exist "%REPO_ROOT%\src\SpaceBattle.!MODULE_NAME!\SpaceBattle.!MODULE_NAME!.csproj" (
    if not exist "%COVERAGE_DIR%" mkdir "%COVERAGE_DIR%"
    set "MODULE_FILE=%COVERAGE_DIR%\!MODULE_NAME!.json"
    if exist "!MODULE_FILE!" del /f /q "!MODULE_FILE!"
    dotnet test "!TEST_PROJECT!" --configuration Release %NO_BUILD_FLAG% /p:CollectCoverage=true "/p:CoverletOutput=!MODULE_FILE!" "/p:Include=[SpaceBattle.!MODULE_NAME!]*" "/p:Exclude=[SpaceBattle.*.Tests]*"
    set "EXIT_CODE=!ERRORLEVEL!"
    if "!EXIT_CODE!"=="0" (
        call :verify_coverage "!MODULE_FILE!" "SpaceBattle.!MODULE_NAME!"
        set "EXIT_CODE=!ERRORLEVEL!"
    )
) else (
    echo [INFO] Module "!MODULE_NAME!" has no production project under src\; running tests without code coverage.
    dotnet test "!TEST_PROJECT!" --configuration Release %NO_BUILD_FLAG%
    set "EXIT_CODE=!ERRORLEVEL!"
)
popd >nul
exit /b !EXIT_CODE!

:run_all
if not exist "%COVERAGE_DIR%" mkdir "%COVERAGE_DIR%"
if exist "%MERGED_FILE%" del /f /q "%MERGED_FILE%"

pushd "%REPO_ROOT%" >nul
dotnet test SpaceBattle.slnx --configuration Release %NO_BUILD_FLAG% /p:CollectCoverage=true "/p:CoverletOutput=%MERGED_FILE%" "/p:MergeWith=%MERGED_FILE%" "/p:Include=[SpaceBattle.*]*" "/p:Exclude=[SpaceBattle.*.Tests]*%%2c[SpaceBattle.App]*" -m:1
set "EXIT_CODE=!ERRORLEVEL!"
if "!EXIT_CODE!"=="0" (
    call :verify_coverage "%MERGED_FILE%" ""
    set "EXIT_CODE=!ERRORLEVEL!"
)
popd >nul
exit /b !EXIT_CODE!

:verify_coverage
set "VERIFY_FILE=%~1"
set "VERIFY_EXPECTED=%~2"
powershell -NoProfile -ExecutionPolicy Bypass -Command ^
    "$ErrorActionPreference = 'Stop';" ^
    "$covPath = '%VERIFY_FILE%';" ^
    "$expectedSingle = '%VERIFY_EXPECTED%';" ^
    "$repoRoot = '%REPO_ROOT%';" ^
    "if (-not (Test-Path -LiteralPath $covPath)) { [Console]::Error.WriteLine('[ERROR] Coverage report not found: ' + $covPath); exit 1 }" ^
    "$raw = Get-Content -LiteralPath $covPath -Raw -Encoding UTF8;" ^
    "if ([string]::IsNullOrWhiteSpace($raw)) { [Console]::Error.WriteLine('[ERROR] Coverage report is empty.'); exit 1 }" ^
    "$data = $raw | ConvertFrom-Json;" ^
    "$props = @($data.PSObject.Properties);" ^
    "if ($props.Count -eq 0) { [Console]::Error.WriteLine('[ERROR] Coverage report contains no modules.'); exit 1 }" ^
    "$present = @{};" ^
    "$failed = New-Object System.Collections.Generic.List[string];" ^
    "foreach ($p in ($props | Sort-Object Name)) {" ^
    "  $short = $p.Name -replace '\.dll$', '';" ^
    "  $present[$short] = $true;" ^
    "  $tl = 0; $cl = 0; $tb = 0; $cb = 0;" ^
    "  foreach ($fp in $p.Value.PSObject.Properties) {" ^
    "    foreach ($cp in $fp.Value.PSObject.Properties) {" ^
    "      foreach ($mp in $cp.Value.PSObject.Properties) {" ^
    "        if ($mp.Value.Lines) { foreach ($lp in $mp.Value.Lines.PSObject.Properties) { $tl++; if ([int]$lp.Value -gt 0) { $cl++ } } }" ^
    "        if ($mp.Value.Branches) { foreach ($br in $mp.Value.Branches) { $tb++; if ([int]$br.Hits -gt 0) { $cb++ } } }" ^
    "      }" ^
    "    }" ^
    "  }" ^
    "  $lpct = if ($tl -eq 0) { 100.0 } else { [Math]::Floor(($cl * 1000.0) / $tl) / 10.0 };" ^
    "  $bpct = if ($tb -eq 0) { 100.0 } else { [Math]::Floor(($cb * 1000.0) / $tb) / 10.0 };" ^
    "  if ($cl -lt $tl -or $cb -lt $tb) {" ^
    "    $failed.Add(('{0} (Line: {1:0.0}%% {2}/{3}, Branch: {4:0.0}%% {5}/{6})' -f $short, $lpct, $cl, $tl, $bpct, $cb, $tb));" ^
    "  }" ^
    "}" ^
    "if (-not [string]::IsNullOrWhiteSpace($expectedSingle)) {" ^
    "  if (-not $present.ContainsKey($expectedSingle)) { $failed.Add($expectedSingle + ' (missing from coverage report)') }" ^
    "} else {" ^
    "  $excluded = @('SpaceBattle.App');" ^
    "  $expectedDirs = Get-ChildItem -LiteralPath (Join-Path $repoRoot 'src') -Directory -Filter 'SpaceBattle.*' | Where-Object { Test-Path (Join-Path $_.FullName ($_.Name + '.csproj')) } | Select-Object -ExpandProperty Name;" ^
    "  foreach ($m in ($expectedDirs | Sort-Object)) {" ^
    "    if ($excluded -contains $m) { continue }" ^
    "    if (-not $present.ContainsKey($m)) { $failed.Add($m + ' (missing from coverage report)') }" ^
    "  }" ^
    "}" ^
    "if ($failed.Count -gt 0) { [Console]::Error.WriteLine('[ERROR] 100%% coverage gate failed: ' + ($failed -join ', ')); exit 1 }" ^
    "Write-Output '[OK] 100%% Line & Branch coverage verified.'"
exit /b !ERRORLEVEL!

:usage
call :print_usage
exit /b 0

:usage_error
call :print_usage 1>&2
exit /b 1

:print_usage
echo Usage:
echo   scripts\coverage.cmd                  Run merged Release coverage and 100%% gate for the entire solution
echo   scripts\coverage.cmd ^<Module^>         Run Release coverage and 100%% gate for a single module
echo.
echo Discovered modules:
for /D %%D in ("%REPO_ROOT%\tests\SpaceBattle.*.Tests") do (
    set "DIR_NAME=%%~nxD"
    if exist "%REPO_ROOT%\tests\!DIR_NAME!\!DIR_NAME!.csproj" (
        set "SHORT_NAME=!DIR_NAME:~12!"
        set "SHORT_NAME=!SHORT_NAME:~0,-6!"
        echo   - !SHORT_NAME!
    )
)
exit /b 0
