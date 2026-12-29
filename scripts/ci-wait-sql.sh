#!/usr/bin/env bash
set -euo pipefail

server="${1:?SQL Server host is required}"
user="${2:?SQL Server user is required}"
password="${3:?SQL Server password is required}"
timeout_seconds="${4:-120}"

deadline=$((SECONDS + timeout_seconds))

until sqlcmd -S "$server" -U "$user" -P "$password" -C -l 5 -b -Q "SELECT 1" >/dev/null 2>&1; do
  if (( SECONDS >= deadline )); then
    echo "SQL Server did not become ready within ${timeout_seconds}s." >&2
    exit 1
  fi

  sleep 3
done

echo "SQL Server is ready."
