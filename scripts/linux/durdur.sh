#!/usr/bin/env bash
# Uygulamayı ve varsa tüneli durdurur. Veriler silinmez (scripts/windows/durdur.ps1'in karşılığı).
source "$(dirname "${BASH_SOURCE[0]}")/ortak.sh"
docker_bekle
dosyalar
$DOCKER compose "${DOSYALAR[@]}" -f docker-compose.tunnel.yml stop || true
echo 'Durduruldu.'
