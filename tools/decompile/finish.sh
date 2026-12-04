#!/usr/bin/env bash
# Applies renames/<path>.json to src-converted/<path> and writes the polished result to src/<path>.
# Usage: bash finish.sh components/pagination.tsx [more paths...]
cd "$(dirname "$0")"
for rel in "$@"; do
  map="renames/${rel}.json"
  mkdir -p "$(dirname "$map")"; [ -f "$map" ] || echo "{}" > "$map"
  mkdir -p "../../frontend/src/$(dirname "$rel")"
  node rename.cjs "../../frontend/src-converted/$rel" "$map" "../../frontend/src/$rel" && node prop-types.cjs "../../frontend/src/$rel" && node polish.cjs "../../frontend/src/$rel"
done
