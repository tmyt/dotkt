#!/usr/bin/env bash
# Refreshes jre.json from the Adoptium API (latest GA Temurin JRE per platform).
#
# Usage: update-jre.sh [--bump-revision]
#
#   --bump-revision  Force a new package version even if no JRE changed
#                    (use this when only the packaging changed).
#
# Package version scheme:
#   {major}.{minor}.{security}.{patch * 10000 + build * 100 + packageRevision}
#   e.g. jdk-21.0.13+11   -> 21.0.13.1100
#        jdk-21.0.13.1+2  -> 21.0.13.10200   (re-spin sorts above the GA build)
# The JRE part comes from the newest release across all platforms (some platforms,
# e.g. windows-aarch64, can lag behind). packageRevision is bumped automatically when
# a platform changes without the newest release changing, and reset to 0 otherwise.
#
# When running under GitHub Actions, writes `changed` and `version` to $GITHUB_OUTPUT.
set -euo pipefail

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
manifest="$here/jre.json"
api="${ADOPTIUM_API:-https://api.adoptium.net/v3}"
bump=false

for arg in "$@"; do
  case "$arg" in
    --bump-revision) bump=true ;;
    *) echo "unknown argument: $arg" >&2; exit 2 ;;
  esac
done

current="$(cat "$manifest")"
feature="$(jq -r '.featureVersion' <<<"$current")"
vendor="$(jq -r '.vendor' <<<"$current")"
impl="$(jq -r '.jvmImpl' <<<"$current")"

new_platforms='{}'
while IFS=$'\t' read -r rid os arch; do
  url="$api/assets/latest/$feature/$impl?image_type=jre&os=$os&architecture=$arch&vendor=$vendor"
  response="$(curl -fsSL --retry 3 --retry-delay 5 "$url")"
  entry="$(jq -c --arg os "$os" --arg arch "$arch" '
      map(select(.binary.image_type == "jre" and .binary.os == $os and .binary.architecture == $arch))
      | first // empty
      | {
          os: $os,
          architecture: $arch,
          releaseName: .release_name,
          openjdkVersion: .version.openjdk_version,
          major: .version.major,
          minor: .version.minor,
          security: .version.security,
          patch: (.version.patch // 0),
          build: .version.build,
          archiveName: .binary.package.name,
          url: .binary.package.link,
          sha256: .binary.package.checksum,
          size: .binary.package.size
        }' <<<"$response")"

  if [[ -z "$entry" ]]; then
    echo "error: no Temurin $feature JRE found for $rid ($os/$arch)" >&2
    exit 1
  fi

  # Never move a platform backwards (e.g. if the API briefly serves an older asset).
  old_entry="$(jq -c --arg rid "$rid" '.platforms[$rid]' <<<"$current")"
  if jq -e --argjson old "$old_entry" --argjson new "$entry" -n '
      ($old.releaseName != null) and
      ([$new.major, $new.minor, $new.security, $new.patch, $new.build] < [$old.major, $old.minor, $old.security, $old.patch, $old.build])' >/dev/null; then
    echo "warning: $rid: API returned $(jq -r .releaseName <<<"$entry"), older than $(jq -r .releaseName <<<"$old_entry"); keeping the current one" >&2
    entry="$old_entry"
  fi

  echo "$rid: $(jq -r .releaseName <<<"$entry")" >&2
  new_platforms="$(jq -c --arg rid "$rid" --argjson e "$entry" '. + {($rid): $e}' <<<"$new_platforms")"
done < <(jq -r '.platforms | to_entries[] | [.key, .value.os, .value.architecture] | @tsv' <<<"$current")

# Keep the matching upstream source pin for each distinct release, including lagging hosts.
sources='{}'
for release in $(jq -r '[.[].releaseName] | unique[]' <<<"$new_platforms"); do
  source_entry="$(jq -c --arg name "$release" '.sources[$name] // empty' <<<"$current")"
  if [[ -z "$source_entry" ]]; then
    tag="$(jq -rn --arg name "$release" '$name | @uri')"
    source_entry="$(curl -fsSL --retry 3 "https://api.github.com/repos/adoptium/temurin$feature-binaries/releases/tags/$tag" |
      jq -ce '[.assets[] | select(.name | test("-jdk-sources_.*tar[.]gz$"))]
        | select(length == 1) | first | select(.digest | test("^sha256:[a-f0-9]{64}$"))
        | {archiveName: .name, url: .browser_download_url, sha256: (.digest | split(":")[1])}')"
  fi
  sources="$(jq -c --arg name "$release" --argjson entry "$source_entry" '.[$name] = $entry' <<<"$sources")"
done

platforms_changed="$(jq -n --argjson a "$(jq -c .platforms <<<"$current")" --argjson b "$new_platforms" '$a != $b')"

if [[ "$platforms_changed" != "true" && "$bump" != "true" ]] &&
   jq -e --argjson sources "$sources" '.sources == $sources' <<<"$current" >/dev/null; then
  echo "JRE manifest is up to date ($(jq -r .version <<<"$current"))." >&2
  [[ -n "${GITHUB_OUTPUT:-}" ]] && { echo "changed=false"; echo "version=$(jq -r .version <<<"$current")"; } >>"$GITHUB_OUTPUT"
  exit 0
fi

newest="$(jq -c 'to_entries | map(.value) | max_by([.major, .minor, .security, .patch, .build])' <<<"$new_platforms")"
newest_name="$(jq -r .releaseName <<<"$newest")"

# Same JRE-derived base version as the current package version -> next revision, else 0.
# (Compared numerically, so a re-release under a new name but the same numbers still bumps.)
revision="$(jq -r --argjson newest "$newest" '
    (.packageRevision // 0) as $oldRev
    | ((.version // "0.0.0.0") | split(".") | map(tonumber)) as $old
    | [$newest.major, $newest.minor, $newest.security, ($newest.patch * 10000 + $newest.build * 100)] as $base
    | if [$old[0], $old[1], $old[2], ($old[3] - $oldRev)] == $base then $oldRev + 1 else 0 end' <<<"$current")"

version="$(jq -r --argjson rev "$revision" '
    if .build > 99 then error("build number \(.build) does not fit the version scheme")
    elif $rev > 99 then error("packageRevision \($rev) does not fit the version scheme")
    else "\(.major).\(.minor).\(.security).\(.patch * 10000 + .build * 100 + $rev)" end' <<<"$newest")"

jq --arg version "$version" --arg newest "$newest_name" --argjson rev "$revision" --argjson platforms "$new_platforms" --argjson sources "$sources" '
    {
      featureVersion,
      vendor,
      jvmImpl,
      version: $version,
      jreReleaseName: $newest,
      packageRevision: $rev,
      platforms: $platforms,
      sources: $sources
    }' <<<"$current" >"$manifest.tmp"
mv "$manifest.tmp" "$manifest"

echo "Updated JRE manifest: $version (newest JRE: $newest_name)" >&2
[[ -n "${GITHUB_OUTPUT:-}" ]] && { echo "changed=true"; echo "version=$version"; } >>"$GITHUB_OUTPUT"
exit 0
