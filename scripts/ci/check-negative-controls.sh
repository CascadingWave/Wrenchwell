#!/usr/bin/env bash
# C-10 (PLT-10 AC5): the isolation result must show the negative controls ran and passed, so an isolation suite that
# silently ran nothing never counts as green.
#   bash scripts/ci/check-negative-controls.sh <isolation .trx> <prefix> [<prefix>...]
# For each prefix (for example NC1, NC2) at least one test whose method name starts with "<prefix>_" ran with outcome
# Passed and none failed. Prints the count per prefix and the totals of the result file. Exit 0 ok, 1 missing or failed.
set -u
trx="${1:-}"; shift || true
[ -n "$trx" ] && [ -f "$trx" ] && [ $# -gt 0 ] || { echo "usage: check-negative-controls.sh <trx> <prefix>..." >&2; exit 1; }
node -e '
  const fs = require("fs");
  const [file, ...prefixes] = process.argv.slice(1);
  const xml = fs.readFileSync(file, "utf8");
  const results = [...xml.matchAll(/<UnitTestResult\b[^>]*\btestName="([^"]+)"[^>]*\boutcome="([^"]+)"/g)].map((m) => ({ name: m[1], outcome: m[2] }));
  let ok = true;
  console.log(`isolation result: ${results.length} test(s), ${results.filter((r) => r.outcome === "Passed").length} passed`);
  for (const p of prefixes) {
    const mine = results.filter((r) => (r.name.split(".").pop() || "").startsWith(p + "_"));
    const passed = mine.filter((r) => r.outcome === "Passed").length;
    const failed = mine.length - passed;
    console.log(`negative control ${p}: ${mine.length} ran, ${passed} passed, ${failed} not passed`);
    if (passed === 0 || failed > 0) ok = false;
  }
  process.exit(ok ? 0 : 1);
' "$trx" "$@"
