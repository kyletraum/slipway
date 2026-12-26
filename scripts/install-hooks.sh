#!/bin/sh
# Git does not clone hooks or this setting, so each clone runs this once.
set -e
git config core.hooksPath .githooks
echo "hooks installed: core.hooksPath -> .githooks"
