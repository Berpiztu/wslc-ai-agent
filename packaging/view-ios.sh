#!/bin/sh
# The Mac's side of view-ios.ps1: view-ios.sh <port> [simulator]
# Serves the booted simulator as a page on the Mac's own loopback.
root="$HOME/wslc-agent-ios-view"
# The last serve-sim whose native part also runs on Intel Macs.
version="0.1.49"
PATH="$root/node/bin:/usr/local/bin:/opt/homebrew/bin:$PATH"
export PATH
cd "$root" || exit 1
command -v node >/dev/null || { echo "Node 20 or later is not on this Mac." >&2; exit 1; }
if [ ! -d node_modules/serve-sim ]; then
    [ -f package.json ] || echo '{"private":true}' >package.json
    npm install --ignore-scripts --no-audit --no-fund "serve-sim@$version" || exit 1
fi
# JPEG: a Mac that is a virtual machine has no H.264 encoder, and the page
# waits for it, "connecting", with the picture stopped.
port="$1"
shift
[ -n "$1" ] || set --
exec node node_modules/serve-sim/dist/serve-sim.js --port "$port" --codec mjpeg "$@"
