#!/bin/bash
set -euo pipefail

process_match='^([^[:space:]]*/)?dotnet[[:space:]]+([^[:space:]]*/)?FrnRA\.Client\.dll([[:space:]]|$)|^([^[:space:]]*/)?FrnRA\.Client([[:space:]]|$)'
if pgrep -f "$process_match" >/dev/null; then
    echo "Processo in esecuzione"
    exit 0
fi

cd -- "$(dirname -- "$0")"
if [[ -f libcoreclr.so ]]; then
    exec ./FrnRA.Client
fi

for host in "$(command -v dotnet || true)" /opt/dotnet/dotnet; do
    [[ -n "$host" && -x "$host" ]] || continue
    runtimes="$("$host" --list-runtimes 2>/dev/null)" || continue
    if grep -qE '^Microsoft\.NETCore\.App 10\.0\.' <<< "$runtimes"; then
        exec "$host" FrnRA.Client.dll
    fi
done

echo "Runtime .NET 10 non trovato. Esegui frnraclientupdater.sh per preparare il runtime." >&2
exit 1
