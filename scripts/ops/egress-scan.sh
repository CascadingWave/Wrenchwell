#!/bin/sh
# Wrenchwell packaged-artifact egress scan (PLT-04 AC3): see egress-scan.mjs --help. Needs Node.js 20+ (build host).
command -v node >/dev/null 2>&1 || { echo "egress-scan needs Node.js (node) on the build host" >&2; exit 2; }
exec node "$(dirname -- "$0")/egress-scan.mjs" "$@"
