#!/usr/bin/env bash
# SPDX-License-Identifier: MIT
# Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack
#
# Opens a story in the monorepo, in Ready, when its Site names an older version of the React
# packages than it could take: the newest npm holds that is not newer than the monorepo's Stack
# pin. One story at a time, and only once npm has held the named version for more than DAYS days,
# so the Site moves at most about once a week however often publish.yml is dispatched. publish.yml
# runs this file after its `publish` job; the tests call it the same way (NSail.Harness.Tests,
# ReactPackagesBehindTests).
#
#   react-packages-behind.sh      (GH_TOKEN: a token that reads the monorepo and writes its board)
#       prints the story it opened, or why none is due. Exits non-zero, with nothing opened, when
#       npm or GitHub does not answer or the Site names no one exact version.
set -euo pipefail

MONO=nsail-ar/nsail
SITE=src/Apps/Site/NSail.Site.Astro/package.json
DAYS=7
TITLE="chore(site): the Site takes the Stack's React packages at"
# How a later run knows its own story, whatever becomes of the title.
MARK='<!-- react-packages-behind -->'
EXACT='^[0-9]+\.[0-9]+\.[0-9]+$'
# jq: a version as numbers, which compare in order (0.1.999 is under 0.1.2445).
NUMBERS='def numbers: split(".") | map(tonumber);'

fail() {
  echo "::error::$1"
  exit 1
}

on_main() {
  gh api "repos/$MONO/contents/$1?ref=main" -H "Accept: application/vnd.github.raw"
}

named=$(on_main "$SITE" | jq -r '[.dependencies["@nsail/stack", "@nsail/ui"]] | unique | join(" and ")')
[[ "$named" =~ $EXACT ]] || fail "the Site names no one exact version of @nsail/stack and @nsail/ui: '$named'"
pin=$(on_main Directory.Build.props | sed -n 's:.*<NSailStackVersion>\(.*\)</NSailStackVersion>.*:\1:p')
[[ "$pin" =~ $EXACT ]] || fail "the monorepo's Stack pin is no exact version: '$pin'"

# `publish` puts @nsail/ui on npm after @nsail/stack, so a version of ui has its stack. `time`
# alone would not do: it keeps the versions npm no longer serves.
npm=$(npm view @nsail/ui versions time --json)
newest=$(jq -r --arg pin "$pin" --arg exact "$EXACT" "$NUMBERS"'
  [.versions[] | select(test($exact)) | select(numbers <= ($pin | numbers))] | max_by(numbers) // ""' <<< "$npm")
[ -n "$newest" ] || fail "npm holds no version of @nsail/ui up to the Stack pin $pin"

if [ "$(jq -n --arg named "$named" --arg newest "$newest" "$NUMBERS"'($named | numbers) >= ($newest | numbers)')" = true ]; then
  echo "no story: the Site is at the newest version already ($named; npm holds none newer up to the Stack pin $pin)"
  exit 0
fi

taken=$(jq -r --arg named "$named" '.time[$named] // ""' <<< "$npm")
[ -n "$taken" ] || fail "npm does not say when it took $named, the version the Site names"
due=$(jq -n --arg taken "$taken" --argjson days "$DAYS" \
  'now - ($taken | sub("\\.[0-9]+Z$"; "Z") | fromdateiso8601) > $days * 86400')
if [ "$due" != true ]; then
  echo "no story: the version the Site names, $named, has been on npm for $DAYS days or less (since $taken)"
  exit 0
fi

open=$(gh api --paginate "repos/$MONO/issues?state=open&per_page=100" | jq -rs --arg mark "$MARK" --arg title "$TITLE" '
  [.[][] | select(.pull_request | not) | select((.title | startswith($title)) or ((.body // "") | contains($mark)))]
  | .[0].html_url // ""')
if [ -n "$open" ]; then
  echo "no story: one this run opened before is still open ($open)"
  exit 0
fi

# Read before the story exists: a board that does not answer leaves nothing open.
project=$(gh project view 1 --owner nsail-ar --format json | jq -er .id)
status=$(gh project field-list 1 --owner nsail-ar --format json | jq -ec '.fields[] | select(.name == "Status")')
field=$(jq -er .id <<< "$status")
ready=$(jq -er '.options[] | select(.name == "Ready") | .id' <<< "$status")

body="## Summary

The Site names \`@nsail/stack\` and \`@nsail/ui\` at $named, and npm holds $newest, which the Stack pin already covers. Both packages move to $newest, so the Site gets the fixes and the look the rest of the house already has.

El Site nombra \`@nsail/stack\` y \`@nsail/ui\` en $named, y npm ya tiene la $newest, que el pin del Stack ya cubre. Los dos paquetes pasan a $newest, así el Site recibe los arreglos y el aspecto que el resto de la casa ya tiene.

## Acceptance Criteria

- [ ] **AC1** — When the Site is installed, \`@nsail/stack\` and \`@nsail/ui\` are both at exactly $newest, in \`$SITE\` and in the root \`package-lock.json\`.
- [ ] **AC2** — When the new kit makes a page pass its script-weight ceiling (\`ScriptWeightTests\`), the ceiling is set again to the page's new weight in the same PR, which says why.
- [ ] **K1** — Keeps: the Site builds, its tests pass, and its pages and Mi cuenta work as before.

## Notes

- One exact version for both packages, never a range.
- What the new kit changed in its API is adapted in the Site, in the same PR.
- Out of scope: the Stack's NuGet pin (\`NSailStackVersion\`), which moves in a PR of its own.

$MARK"

url=$(gh issue create -R "$MONO" --title "$TITLE $newest" --body "$body" \
  --label area:site --label claude:sonnet --label size:s --label no-walk)
# Left open outside Ready, the story would be built by nobody and hold back every later one.
if ! { item=$(gh project item-add 1 --owner nsail-ar --url "$url" --format json | jq -er .id) &&
  gh project item-edit --project-id "$project" --id "$item" --field-id "$field" --single-select-option-id "$ready" > /dev/null; }; then
  gh issue close "$url" --reason "not planned" --comment "The board did not take it into Ready; a later run opens it again." ||
    fail "$url is open and not in Ready, and could not be closed: put it in Ready by hand"
  fail "the board did not take $url into Ready: closed, a later run opens it again"
fi
echo "opened $url: the Site moves from $named to $newest"
