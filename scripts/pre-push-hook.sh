#!/usr/bin/env bash
# The pre-push hook body; .git/hooks/pre-push is a stub that execs this file
# (installed by scripts/test-tier.sh --install-hook). It runs no tests. It
# refuses three things:
#
#   1. A branch push whose commit has no recorded t0 pass for its exact
#      contents. scripts/test-tier.sh t0 records one in logs/t0-pass/<tree id>
#      when it passes on a clean checkout (scripts/tree-key.sh).
#   2. A push to main that is not a fast-forward to a v* release tag, or that
#      deletes main.
#   3. A v* tag whose version differs from the one in the tree (#1627).
#
# git gives one line per pushed ref on stdin: <local ref> <local sha>
# <remote ref> <remote sha>.
set -uo pipefail
ROOT="$(git rev-parse --show-toplevel)" || exit 1
cd "$ROOT" || exit 1

refuse() {
    printf '\npre-push: REFUSED. %s\n\n' "$1" >&2
    exit 1
}

while read -r _lref lsha rref rsha; do
    [ -n "${lsha:-}" ] || continue
    case "$lsha" in
        *[!0]*) ;;
        *)  # a deletion
            [ "$rref" != refs/heads/main ] || refuse "deleting main is not allowed."
            continue ;;
    esac
    commit="$(git rev-parse --verify --quiet "${lsha}^{commit}" 2>/dev/null || echo "$lsha")"

    case "$rref" in
        refs/tags/v*)
            tag="${rref#refs/tags/}"
            scripts/check-version-consistency.sh --tag "$tag" \
                || refuse "tag $tag and the tree declare different versions. Fix with: scripts/set-version.sh ${tag#v}, commit, re-tag."
            continue ;;
        refs/tags/*)
            continue ;;
        refs/heads/main)
            git describe --exact-match --tags --match 'v*' "$commit" >/dev/null 2>&1 \
                || refuse "main may only move to a v* release tag; $commit is not one."
            case "$rsha" in
                *[!0]*) git merge-base --is-ancestor "$rsha" "$commit" 2>/dev/null \
                    || refuse "main would not fast-forward from $rsha (fetch first?)." ;;
            esac
            ;;
    esac

    tree="$(git rev-parse "${commit}^{tree}")"
    if [ ! -f "logs/t0-pass/$tree" ]; then
        refuse "no t0 pass is recorded for the contents of $(git log -1 --format='%h %s' "$commit").
  Commit everything, run scripts/test-tier.sh t0 (a few minutes), then push again.
  Last result: logs/t0-latest/summary.txt"
    fi
    echo "pre-push: $(git log -1 --format=%h "$commit") passed $(sed -n 's/^tier=//p' "logs/t0-pass/$tree") at $(sed -n 's/^finished=//p' "logs/t0-pass/$tree")"
done
exit 0
