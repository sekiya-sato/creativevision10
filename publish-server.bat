@echo off
chcp 65001 >nul
setlocal
set "DOTNET_ENVIRONMENT=Development"
set "ASPNETCORE_ENVIRONMENT=Development"
REM Windows/Linux x64 の公開ZIPを作成する。省略時はリポジトリ直下の versions の版数。
set "RELEASE_VERSION=%~1"
if "%RELEASE_VERSION%"=="" (
	powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0publish-server.ps1"
) else (
	powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0publish-server.ps1" -Version "%RELEASE_VERSION%"
)
exit /b %errorlevel%
