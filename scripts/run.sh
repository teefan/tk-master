#!/usr/bin/env bash
# Build (if needed) and run TK Master from source.
# Usage: ./scripts/run.sh [--port 5188] [--no-browser] [--game-dir "/path/to/Total War THREE KINGDOMS"]
set -euo pipefail
cd "$(dirname "$0")/.."
exec dotnet run --project src/TkMaster -c Release -- "$@"
