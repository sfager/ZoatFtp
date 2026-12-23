#!/usr/bin/env bash
# Appends every symbol reported by RS0016 to the project's PublicAPI.Unshipped.txt (kept sorted, no duplicates).
# Usage: scripts/update-public-api.sh src/ZoatFtp.Abstractions
set -euo pipefail
project="$1"
file="$project/PublicAPI.Unshipped.txt"
tmp="$(mktemp)"
dotnet build "$project" -warnaserror 2>&1 \
  | grep -o "error RS0016: Symbol '.*' is not part of the declared public API" \
  | sed -E "s/^error RS0016: Symbol '(.*)' is not part of the declared public API$/\1/" > "$tmp" || true
# Append only symbols not already listed, so the existing order (and the diff) stays stable.
LC_ALL=C sort -u "$tmp" > "$tmp.sorted"
grep -vxF -f "$file" "$tmp.sorted" >> "$file" || true
rm -f "$tmp" "$tmp.sorted"
echo "$(wc -l < "$file") lines in $file"
