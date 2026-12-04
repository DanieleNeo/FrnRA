@echo off
setlocal
if "%~1"=="" (
	echo Uso: %~nx0 utente@host:/percorso/client/ [linux-arm^|linux-arm64^|linux-x64] 1>&2
  exit /b 2
)

set "runtime=%~2"
if not defined runtime set "runtime=linux-arm"
if not "%runtime%"=="linux-arm" if not "%runtime%"=="linux-arm64" if not "%runtime%"=="linux-x64" (
  echo Runtime Linux non supportato. 1>&2
  exit /b 2
)
set "output=%~dp0..\.artifacts\client\scp-%runtime%"
dotnet publish "%~dp0..\FrnRA.Client\FrnRA.Client.csproj" -c Release -r "%runtime%" --self-contained false -o "%output%"
if errorlevel 1 exit /b 1
rem Non sovrascrivere la configurazione MQTT sul dispositivo.
del "%output%\appsettings.json"
if exist "%output%\appsettings.json" exit /b 1
scp -r "%output%\*" "%~1"
exit /b %errorlevel%
