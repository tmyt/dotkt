#!/usr/bin/env bash
# Pack one or more host runtimes, independently of the DotKt release feed.
set -euo pipefail
cd "$(dirname "${BASH_SOURCE[0]}")"
root="$(cd ../.. && pwd)"
version="$(jq -er .version jre.json)"
output="$root/build/jre/$version"
mkdir -p "$root/build/jre/downloads" "$output/packages"
work="$(mktemp -d "$root/build/jre/pack.XXXXXX")"
trap 'rm -rf "$work"' EXIT

digest() {
  if command -v sha256sum >/dev/null; then sha256sum "$1"; else shasum -a 256 "$1"; fi | cut -d' ' -f1
}

fetch() {
  local archive expected url
  archive="$root/build/jre/downloads/$(jq -er .archiveName <<<"$1")" || return 1
  expected="$(jq -er .sha256 <<<"$1")" || return 1
  url="$(jq -er .url <<<"$1")" || return 1
  if [[ ! -f "$archive" || "$(digest "$archive")" != "$expected" ]]; then
    curl -fsSL --retry 3 "$url" -o "$work/download" || return 1
    [[ "$(digest "$work/download")" == "$expected" ]] || {
      echo "SHA-256 mismatch for $archive" >&2
      return 1
    }
    mv "$work/download" "$archive" || return 1
  fi
  echo "$archive"
}

if [[ "$*" == --sources ]]; then
  mkdir -p "$output/sources"
  for release in $(jq -r '[.platforms[].releaseName] | unique[]' jre.json); do
    source_archive="$(fetch "$(jq -ce --arg name "$release" '.sources[$name]' jre.json)")"
    cp "$source_archive" "$output/sources/"
  done
  exit 0
fi

if (( $# == 0 )); then
  set -- $(jq -r '.platforms | keys[]' jre.json)
fi
for rid in "$@"; do
  entry="$(jq -ce --arg rid "$rid" '.platforms[$rid]' jre.json)" || {
    echo "Unknown host RID: $rid" >&2
    exit 1
  }
  release="$(jq -er .releaseName <<<"$entry")"
  jq -e --arg name "$release" '.sources[$name].sha256' jre.json >/dev/null
  echo "Packing $rid ($release) as $version"
  archive="$(fetch "$entry")"
  stage="$(mktemp -d "$work/host.XXXXXX")"
  case "$archive" in
    *.zip) unzip -q "$archive" -d "$stage" ;;
    *.tar.gz) tar -xzf "$archive" -C "$stage" ;;
    *) echo "Unknown archive type: $archive" >&2; exit 1 ;;
  esac
  # Normalize the macOS bundle and materialize legal/ symlinks for NuGet.
  top=("$stage"/*)
  [[ ${#top[@]} == 1 ]]
  home="${top[0]}"
  [[ "$rid" == osx-* ]] && home="$home/Contents/Home"
  launcher=java
  [[ "$rid" == win-* ]] && launcher=java.exe
  for file in bin/$launcher release NOTICE legal/java.base/LICENSE; do
    [[ -s "$home/$file" ]] || { echo "Missing $file in $archive" >&2; exit 1; }
  done
  cp -RL "$home" "$stage/jre"
  dotnet pack DotKt.Build.Jre.csproj --nologo -v:q -o "$output/packages" \
    -p:Version="$version" -p:HostRid="$rid" -p:JreReleaseName="$release" \
    -p:JreDirectory="$stage/jre" -p:BaseIntermediateOutputPath="$stage/obj/" \
    -p:RepositoryCommit="$(git rev-parse HEAD)"
done
