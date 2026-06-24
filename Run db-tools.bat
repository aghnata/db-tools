@echo off
start "DBSyncApp" cmd.exe /k "cd /d ""%~dp0db-tools-be"" && dotnet run"
start "DBSyncFE" cmd.exe /k "cd /d ""%~dp0db-tools-fe"" && npm start"