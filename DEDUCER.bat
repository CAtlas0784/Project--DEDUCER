@echo off
setlocal
cd /d "%~dp0"
set "EXE=src\Deducer.App\bin\Release\net10.0-windows\Deducer.exe"
if /i "%~1"=="build" goto build
if exist "%EXE%" if exist "web\dist\index.html" goto start

:build
where dotnet >nul 2>nul
if errorlevel 1 (
    echo .NET 10 SDK is required: https://dotnet.microsoft.com/download
    where winget >nul 2>nul
    if not errorlevel 1 (
        choice /c YN /m "Install .NET 10 SDK via winget now?"
        if not errorlevel 2 (
            winget install --id Microsoft.DotNet.SDK.10 -e --accept-source-agreements --accept-package-agreements
            echo Please close this window and run DEDUCER.bat again in a new terminal.
            pause
            exit /b 1
        )
    )
    goto fail
)

where npm >nul 2>nul
if errorlevel 1 (
    echo Node.js is required: https://nodejs.org
    where winget >nul 2>nul
    if not errorlevel 1 (
        choice /c YN /m "Install Node.js LTS via winget now?"
        if not errorlevel 2 (
            winget install --id OpenJS.NodeJS.LTS -e --accept-source-agreements --accept-package-agreements
            echo Please close this window and run DEDUCER.bat again in a new terminal.
            pause
            exit /b 1
        )
    )
    goto fail
)

if not exist "config\settings.json" copy "config\settings.example.json" "config\settings.json" >nul
pushd web
call npm install --no-audit --no-fund || (popd & goto fail)
call npm run build || (popd & goto fail)
popd
dotnet build src\Deducer.App -c Release -v q || goto fail

:start
start "" "%EXE%"
exit /b 0

:fail
echo Build failed.
pause
exit /b 1
