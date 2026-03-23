@echo off
REM ─────────────────────────────────────────────────────────────────
REM  Build WorkstationMonitor
REM  Nécessite : .NET SDK 6+ (ou SDK avec net48 support)
REM  Exécuter en administrateur pour publier en tant que service
REM ─────────────────────────────────────────────────────────────────

echo [BUILD] Compilation de WorkstationMonitor...
cd "C:\Users\vpannier\Downloads\WorkstationMonitor"
dotnet publish WorkstationMonitor.csproj ^
    -c Release ^
    -r win-x64 ^
    --self-contained false ^
    -o publish\

if %ERRORLEVEL% NEQ 0 (
    echo [ERREUR] La compilation a echoue.
    pause
    exit /b 1
)

cd "C:\Users\vpannier\Downloads\WorkstationMonitor\publish"
CALL WorkstationMonitor.exe --console
echo.
echo [OK] Compilation reussie. Binaires dans : publish\
echo.
echo Pour installer le service :
echo   cd publish
REM echo   powershell -ExecutionPolicy Bypass -File ..\ServiceManager.ps1 -Action install
echo.
REM pause
REM eventvwr