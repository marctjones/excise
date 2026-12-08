#!/usr/bin/env bash
# The key scripts/check.sh records a pass under (logs/check-pass/<key>), read
# by scripts/pre-push-hook.sh.
#
# It is the git tree id of HEAD, i.e. the exact file contents a push sends, but
# only when the checkout has no uncommitted changes and no untracked files:
# otherwise the build saw files the push would not send, and the key is
# "dirty", which no pushed commit can match. Rewording a commit message keeps
# the tree, and so keeps the pass.
cd "$(git rev-parse --show-toplevel)" || exit 1
if [ -z "$(git status --porcelain)" ]; then
    git rev-parse 'HEAD^{tree}'
else
    echo dirty
fi
