# Restarts the reference original app on 4534 against the test DB poultry_erp (secrets are not printed).
PID=$(netstat -ano | grep ":4534 .*LISTENING" | awk '{print $5}' | head -1); [ -n "$PID" ] && taskkill //F //PID $PID >/dev/null
cd /d/poultry/reference-original
URL=$(grep '^DATABASE_URL=' /d/poultry/dist/.env | sed -E 's/^DATABASE_URL="?([^"]*)"?/\1/')
export DATABASE_URL=$(echo "$URL" | sed 's#/poultry_erp_restore#/poultry_erp#')
export PORT=4534 HOSTNAME=127.0.0.1 GOOGLE_DRIVE_CLIENT_KEY= GOOGLE_DRIVE_CLIENT_SECRET= SMTP_HOST=127.0.0.1 SMTP_PORT=1
nohup node server-start.mjs > /d/poultry/reference-original.log 2>&1 &
for i in $(seq 1 30); do sleep 1; curl -s -o /dev/null http://127.0.0.1:4534/login && { echo "original up"; exit 0; }; done; echo "original not up"
