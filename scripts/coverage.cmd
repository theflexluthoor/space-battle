@echo off
setlocal EnableExtensions EnableDelayedExpansion

for %%I in ("%~dp0..") do set "REPO_ROOT=%%~fI"
set "COVERAGE_DIR=%REPO_ROOT%\coverage"
set "MERGED_FILE=%COVERAGE_DIR%\coverage.json"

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
    set "SHORT_NAME=!DIR_NAME:~12!"
    set "SHORT_NAME=!SHORT_NAME:~0,-6!"
    if /I "!SHORT_NAME!"=="!NORMALIZED!" (
        set "MODULE_NAME=!SHORT_NAME!"
        set "TEST_PROJECT=tests\!DIR_NAME!\!DIR_NAME!.csproj"
    )
)

if not defined TEST_PROJECT (
    echo [ERROR] Unknown module: "%RAW_MODULE%"
    echo.
    goto :usage_error
)

if not exist "%COVERAGE_DIR%" mkdir "%COVERAGE_DIR%"
set "MODULE_FILE=%COVERAGE_DIR%\!MODULE_NAME!.json"
if exist "!MODULE_FILE!" del /f /q "!MODULE_FILE!"

pushd "%REPO_ROOT%" >nul
if exist "%REPO_ROOT%\src\SpaceBattle.!MODULE_NAME!" (
    dotnet test "!TEST_PROJECT!" /p:CollectCoverage=true "/p:CoverletOutput=!MODULE_FILE!" "/p:Include=[SpaceBattle.!MODULE_NAME!]*"
) else (
    dotnet test "!TEST_PROJECT!" /p:CollectCoverage=true "/p:CoverletOutput=!MODULE_FILE!"
)
set "EXIT_CODE=!ERRORLEVEL!"
popd >nul
exit /b !EXIT_CODE!

:run_all
if not exist "%COVERAGE_DIR%" mkdir "%COVERAGE_DIR%"
if exist "%MERGED_FILE%" del /f /q "%MERGED_FILE%"

pushd "%REPO_ROOT%" >nul
dotnet test SpaceBattle.slnx /p:CollectCoverage=true "/p:CoverletOutput=%MERGED_FILE%" "/p:MergeWith=%MERGED_FILE%" -m:1
set "EXIT_CODE=!ERRORLEVEL!"
popd >nul
exit /b !EXIT_CODE!

:usage
call :print_usage
exit /b 0

:usage_error
call :print_usage
exit /b 1

:print_usage
echo Usage:
echo   scripts\coverage.cmd                  Run merged coverage for the entire solution
echo   scripts\coverage.cmd ^<Module^>         Run coverage for a single module
echo.
echo Discovered modules:
for /D %%D in ("%REPO_ROOT%\tests\SpaceBattle.*.Tests") do (
    set "DIR_NAME=%%~nxD"
    set "SHORT_NAME=!DIR_NAME:~12!"
    set "SHORT_NAME=!SHORT_NAME:~0,-6!"
    echo   - !SHORT_NAME!
)
exit /b 0
