#!/usr/bin/env bash
# Stop the rewrite API, rebuild, and start it on 5180 against the SQL Server test database (poultry_mssql).
cd /d/poultry/dist/rewrite/backend || exit 1
PID=$(netstat -ano | grep '127.0.0.1:5180' | grep LISTENING | awk '{print $5}' | head -1)
[ -n "$PID" ] && taskkill //PID "$PID" //F > /dev/null 2>&1
sleep 1
OUT=$(dotnet build -nologo -v q 2>&1)
if ! echo "$OUT" | grep -q "Build succeeded"; then echo "$OUT" | grep -E "error" | sed 's/\[.*\]//' | sort -u | head -30; exit 1; fi
echo "$OUT" | grep -E "warning CS" | sed 's/\[.*\]//' | sort -u | head -5
export SQLSERVER_CONNECTION='Server=.\SQLEXPRESS;Database=poultry_mssql;Integrated Security=true;TrustServerCertificate=true'
export GOOGLE_DRIVE_CLIENT_KEY= GOOGLE_DRIVE_CLIENT_SECRET= SMTP_HOST=127.0.0.1 SMTP_PORT=1 ASPNETCORE_ENVIRONMENT=Development
nohup dotnet bin/Debug/net10.0/Poultry.Api.dll --urls http://127.0.0.1:5180 > /d/poultry/rewrite-api.log 2>&1 &
for i in 1 2 3 4 5 6 7 8 9 10; do sleep 1; curl -s http://127.0.0.1:5180/health > /dev/null && { echo "API up"; exit 0; }; done
echo "API failed to start"; tail -20 /d/poultry/rewrite-api.log; exit 1
