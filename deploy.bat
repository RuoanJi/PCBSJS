@echo off
setlocal enabledelayedexpansion

set "ENV_FILE=%~dp0.env"
if exist "%ENV_FILE%" (
    for /f "usebackq eol=# tokens=1,* delims==" %%A in ("%ENV_FILE%") do (
        set "KEY=%%~A"
        set "VAL=%%~B"
        if not "!KEY!"=="" if not "!VAL!"=="" (
            set "!KEY!=!VAL!"
        )
    )
)

set "SOURCE_DIR=%~1"
if not defined SOURCE_DIR set "SOURCE_DIR=%~dp0bin\Debug\net35"
if "%SOURCE_DIR:~-1%"=="\" set "SOURCE_DIR=%SOURCE_DIR:~0,-1%"

if defined PCBS_DEPLOY_DIR (
    set "TARGET_DIR=%PCBS_DEPLOY_DIR%"
) else if defined PCBS_GAME_DIR (
    set "TARGET_DIR=%PCBS_GAME_DIR%\BepInEx\scripts"
) else (
    echo [deploy.bat] PCBS_GAME_DIR / PCBS_DEPLOY_DIR is not set in .env; skipping deploy.
    echo [deploy.bat] Copy .env.example to .env and set PCBS_GAME_DIR to enable auto-deploy.
    exit /b 0
)

if not exist "%TARGET_DIR%" mkdir "%TARGET_DIR%"
copy /Y "%SOURCE_DIR%\PCBSJS.dll" "%TARGET_DIR%\PCBSJS.dll"
if exist "%SOURCE_DIR%\PCBSJS.pdb" copy /Y "%SOURCE_DIR%\PCBSJS.pdb" "%TARGET_DIR%\PCBSJS.pdb"
