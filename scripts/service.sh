#!/bin/bash
# The ImagineVR service out of this repository, as the one program that the Mac app is told to start:
#
#   "client/Builds/ImagineVRCheck.app/Contents/MacOS/ImagineVR Check" -imagineService "$PWD/scripts/service.sh"
#
# The app starts it with no arguments and says on its input what it wants (docs/desktop-service.md). It needs uv
# (https://docs.astral.sh/uv), which fetches Python 3.13 and the libraries the first time.
cd "$(dirname "$0")/../openrouter-api" || exit 1
PATH="$PATH:/opt/homebrew/bin:/usr/local/bin:$HOME/.local/bin"      # an app that was opened from the Finder has little of it
exec uv run --no-project --quiet --python 3.13 --with-requirements requirements.txt python desktop_service.py
