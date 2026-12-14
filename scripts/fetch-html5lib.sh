#!/usr/bin/env bash
# Downloads the html5lib tree-construction cases (maintained in web-platform-tests) for the opt-in
# conformance test. Usage: scripts/fetch-html5lib.sh <target-dir>
set -euo pipefail
dir="${1:?usage: fetch-html5lib.sh <target-dir>}"
mkdir -p "$dir"
api="https://api.github.com/repos/web-platform-tests/wpt/contents/html/syntax/parsing/resources"
raw="https://raw.githubusercontent.com/web-platform-tests/wpt/master/html/syntax/parsing/resources"
for name in $(curl -fsS "$api" | grep '"name"' | sed 's/.*: "\(.*\)".*/\1/' | grep '\.dat$'); do
  curl -fsS -o "$dir/$name" "$raw/$name"
done
echo "downloaded $(ls "$dir" | wc -l) files to $dir"
