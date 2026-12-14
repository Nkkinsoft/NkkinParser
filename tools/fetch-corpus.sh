#!/usr/bin/env bash
# Downloads a set of real-world pages for tools/CorpusCheck. Usage: tools/fetch-corpus.sh <target-dir>
set -uo pipefail
dir="${1:?usage: fetch-corpus.sh <target-dir>}"
mkdir -p "$dir"
ua="Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/124 Safari/537.36"
n=0
for url in \
  https://en.wikipedia.org/wiki/HTML5 https://en.wikipedia.org/wiki/Web_scraping https://example.com \
  https://news.ycombinator.com https://www.python.org https://www.rust-lang.org \
  https://developer.mozilla.org/en-US/docs/Web/HTML https://html.spec.whatwg.org/multipage/parsing.html \
  https://github.com/dotnet/runtime https://www.bbc.com/news https://learn.microsoft.com/en-us/dotnet/csharp/ \
  https://www.w3.org/TR/html52/ https://lite.cnn.com https://old.reddit.com \
  https://www.gnu.org/philosophy/free-sw.html https://docs.python.org/3/library/functions.html \
  https://www.apple.com https://www.wikipedia.org https://www.mozilla.org https://www.ietf.org \
  https://php.net https://golang.org https://kotlinlang.org https://www.debian.org https://arxiv.org/abs/1706.03762; do
  n=$((n+1))
  curl -sL --compressed -m 40 -A "$ua" -o "$dir/page$n.html" "$url" || echo "failed: $url"
done
echo "downloaded $n pages to $dir (pages are third-party content: do not commit them)"
