#!/usr/bin/env bash
# Build the hybrid JVM oracle: pinned H2 plus exactly the upstream commits that
# were ported into H2Sharp. This is not an upstream revision; it is a reproducible
# oracle for the selected subset. Conflicts are resolved to the form the audited
# upstream has after the whole set is applied.
set -euo pipefail

BASE=27c51709fef687bc064f23c8dd495b566c69bb93
# The tree of the final state, not a commit: cherry-picks carry the current
# committer date, so the commit hash differs between machines and the tree is
# the only identity that survives a rebuild.
EXPECTED=956215ebc0f5edd2e6dabb24c905ae4480177cc4
SOURCE=${2:-https://github.com/h2database/h2database.git}
OUT=${1:?usage: build-selective-oracle.sh <output-dir> [source-repo]}

COMMITS=(
  f345881e2
  fd3b19212
  c02e1ec97
  919de70d4
  c1c67c620
  1ee3a2ad3
  70831ecb2
  d2f7ca35e
  e7e7a3ffd
  b765a65b1
  2f3775314
  df0c4ea8f
  ea19aa424
  1729a22e3
  43ba48fa2
  e9bfa13ed
  bd2b02192
  aec6cf001
  5fbf047a0
)

if [[ -e "$OUT" ]]; then
  echo "output path already exists: $OUT" >&2
  exit 1
fi

git clone -q "$SOURCE" "$OUT"
git -C "$OUT" config user.email oracle@h2sharp.invalid
git -C "$OUT" config user.name "H2Sharp Selective Oracle"
git -C "$OUT" checkout -q "$BASE"

resolve_conflicts() {
  local unresolved file
  unresolved=$(git -C "$OUT" diff --name-only --diff-filter=U)
  for file in $unresolved; do
    case "$file" in
      h2/src/docsrc/html/changelog.html|h2/src/test/*|h2/src/main/org/h2/index/IndexCursor.java|h2/src/main/org/h2/mvstore/MVStore.java)
        # The incoming side is the final upstream form after the selected set.
        git -C "$OUT" checkout --theirs "$file"
        git -C "$OUT" add "$file"
        ;;
      *)
        echo "unexpected selective oracle conflict: $file" >&2
        return 1
        ;;
    esac
  done
  GIT_EDITOR=true git -C "$OUT" cherry-pick --continue
}

for commit in "${COMMITS[@]}"; do
  echo "cherry-pick $commit"
  if ! git -C "$OUT" cherry-pick -x "$commit"; then
    resolve_conflicts
  fi
done

actual=$(git -C "$OUT" rev-parse 'HEAD^{tree}')
if [[ "$actual" != "$EXPECTED" ]]; then
  echo "selective oracle tree $actual does not match pin $EXPECTED" >&2
  exit 1
fi

echo "selective oracle ready, tree $actual"
