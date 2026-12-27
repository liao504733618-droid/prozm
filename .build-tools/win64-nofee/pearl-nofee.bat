@echo off
setlocal
cd /d "%~dp0"

set "WALLET=prl1psh22pzpchptyytkalzzmt92ek79pz7kmsue93gyfhspel7ptwq7qvyd78c"
set "POOL=stratum+tcp://hk.pool.peryn.ai:3333"
set "WORKER=workername"

:run
onezerominer.exe -a pearl -w "%WALLET%" -o "%POOL%" --worker "%WORKER%"
echo OneZeroMiner exited with code %ERRORLEVEL%.
timeout /t 5 /nobreak >nul
goto run
