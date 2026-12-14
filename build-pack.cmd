@echo off
rem Tests NkkinParser on net10.0 and net11.0 (both SDKs needed), then packs .nupkg + .snupkg into artifacts\nuget.
rem Optional: set HTML5LIB_DIR to a folder of html5lib .dat files to include the conformance run.
rem Pass --no-pause to run unattended.
cd /d "%~dp0"
if not exist artifacts\nuget mkdir artifacts\nuget
set LOG=artifacts\pack.log
echo NkkinParser build started %DATE% %TIME% > %LOG%
dotnet --list-sdks >> %LOG% 2>&1
dotnet test NkkinParser.Tests\NkkinParser.Tests.csproj -c Release >> %LOG% 2>&1
if errorlevel 1 (echo RESULT=TEST_FAILED >> %LOG% & goto end)
dotnet pack NkkinParser\NkkinParser.csproj -c Release -o artifacts\nuget >> %LOG% 2>&1
if errorlevel 1 (echo RESULT=PACK_FAILED >> %LOG%) else (echo RESULT=OK >> %LOG%)
:end
type %LOG%
if /i not "%~1"=="--no-pause" pause
