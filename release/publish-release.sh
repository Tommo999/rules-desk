#!/usr/bin/env bash
set -euo pipefail

tag=$RELEASE_TAG
repo=$GITHUB_REPOSITORY
if [[ $tag =~ ^v[0-9]+\.[0-9]+\.[0-9]+$ ]]; then
  kind=windows
elif [[ $tag =~ ^foundry-v[0-9]+\.[0-9]+\.[0-9]+$ ]]; then
  kind=foundry
else
  echo "Expected vX.Y.Z or foundry-vX.Y.Z" >&2
  exit 1
fi

work=$(mktemp -d)
gh release download "$tag" --dir "$work"
(
  cd "$work"
  gh attestation verify SHA256SUMS.txt --repo "$repo" --source-ref "refs/tags/$tag"
  sha256sum --check --strict SHA256SUMS.txt
)

draft=$(gh release view "$tag" --json isDraft --jq .isDraft)
latestFeed="https://github.com/$repo/releases/latest/download/releases.win-x64.json"
if [[ $kind = windows ]]; then
  version=${tag#v}
  test -f "$work/RulesDesk-$version-win-x64-Setup.exe"
  test -f "$work/RulesDesk-$version-win-x64-portable.zip"
  package=$(jq -er --arg version "$version" '.Assets | select(length == 1) | .[] | select(.Version == $version and .PackageId == "RulesDeskDesktop") | .FileName' "$work/releases.win-x64.json")
  [[ $package =~ ^RulesDeskDesktop-[a-zA-Z0-9.-]+-full\.nupkg$ ]]
  test -f "$work/$package"
  if [[ $draft = true ]]; then
    gh release edit "$tag" --draft=false --latest
  fi
  curl --fail --silent --show-error --location --retry 6 --retry-all-errors "$latestFeed" -o "$work/public-feed.json"
  cmp "$work/releases.win-x64.json" "$work/public-feed.json"
  exit 0
fi

version=${tag#foundry-v}
package="rules-desk-$version.zip"
manifest="$work/module.json"
branch=refs/heads/foundry-manifest
stable="https://raw.githubusercontent.com/$repo/foundry-manifest/module.json"
download="https://github.com/$repo/releases/download/$tag/$package"
jq -e --arg version "$version" --arg stable "$stable" --arg download "$download" \
  '.id == "rules-desk" and .version == $version and .manifest == $stable and .download == $download' "$manifest"
unzip -p "$work/$package" module.json | cmp "$manifest" -

# GitHub can treat the first published release as Latest. Require the Windows feed first.
curl --fail --silent --show-error --location "$latestFeed" -o "$work/windows-feed.json"
previous=$(git ls-remote origin "$branch" | cut -f1)
parent=()
if [[ -n $previous ]]; then
  git fetch origin "$branch"
  parent=(-p "$previous")
  current=$(git show "$previous:module.json" | jq -er .version)
  [[ $(printf '%s\n%s\n' "$current" "$version" | sort -V | tail -1) == "$version" ]]
fi

if [[ $draft = true ]]; then
  gh release edit "$tag" --draft=false --latest=false
fi
curl --fail --silent --show-error --location --retry 6 --retry-all-errors "$download" -o "$work/public.zip"
cmp "$work/$package" "$work/public.zip"
curl --fail --silent --show-error --location "$latestFeed" -o "$work/current-windows-feed.json"
cmp "$work/windows-feed.json" "$work/current-windows-feed.json"

if [[ -n $previous ]] && git show "$previous:module.json" | cmp -s "$manifest" -; then
  exit 0
fi
git config user.name 'github-actions[bot]'
git config user.email '41898282+github-actions[bot]@users.noreply.github.com'
blob=$(git hash-object -w "$manifest")
tree=$(printf '100644 blob %s\tmodule.json\n' "$blob" | git mktree)
commit=$(git commit-tree "$tree" "${parent[@]}" -m "Publish Rules Desk Foundry $version")
git push origin "$commit:$branch"
