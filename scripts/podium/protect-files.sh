#!/bin/bash
# Podium2_Hook_ProtectFiles_Template.sh
#
# Canonical PreToolUse guardrail — blocks Edit/Write tool calls against protected paths.
# PreToolUse fires before the permission-mode check, in every permission mode, so this
# still applies even under --permission-mode bypassPermissions (the mode Stage ⑤/⑥ runs
# Developer under). Nothing else in Podium 2's tooling holds during an unattended build —
# that's the whole reason this exists rather than relying on discipline alone.
#
# Verified live, 2026-09-23: launched a real `claude --bg` session under
# --permission-mode bypassPermissions with this hook registered. A write matching a
# protected pattern was blocked; an unrelated write in the same turn succeeded normally.
#
# Setup (Podium2_Product_Onboarding.md, step 8 — one-time per product):
#   1. Copy this file to <repo_root>/.claude/hooks/protect-files.sh
#   2. On macOS/Linux, make it executable: chmod +x <repo_root>/.claude/hooks/protect-files.sh
#   3. Register it in <repo_root>/.claude/settings.json as a PreToolUse hook,
#      matcher "Edit|Write" — see the onboarding doc for the exact JSON block.
#
# Runs via Git Bash on Windows (Claude Code's default for shell-form hooks when Git Bash
# is installed), or native bash on macOS/Linux. If Git Bash is unavailable on a Windows
# machine, see Podium2_Environment_Notes.md for the PowerShell fallback.
#
# v1.1 (2026-09-29) — jq-free and FAIL-CLOSED. The v1.0 template parsed stdin with `jq`; on a
# machine without jq the path came back empty, no pattern matched, and EVERY write was silently
# allowed (found on the ASIM R3 run, where jq was not installed and no hook was active in the
# build worktree). This version parses with sed and blocks when the tool input mentions
# file_path but no path can be extracted. Also note: on Windows `bash` on PATH may be the WSL
# launcher with no distro, so register the hook WITHOUT a `bash` prefix (the onboarding JSON
# block does) and let Claude Code run it through Git Bash.
#
# Verified live, 2026-09-29: script tests under Git Bash (block .env, .git/ and secret paths,
# allow ordinary source and .github/ paths, fail closed on an unparseable file_path) and an
# end-to-end `claude -p` session under --permission-mode bypassPermissions in a build worktree
# (a .env write was blocked, an ordinary write succeeded).
#
# v1.2 (2026-10-05, LiftWell Run 3 finding M-R3-7; Orchestrator approval 2026-10-05) — matches
# PATH SEGMENTS and BASE NAMES, not bare substrings. The v1.1 substring "credentials" blocked
# any path containing that word, so a credentialing product could not create credentials.page.ts
# (the Run 3 workaround was a naming rule). v1.2 still blocks the real secret files (.env*, a .git
# path segment, credentials and secrets files by name, SSH keys, *.pem, *.key) and still FAILS
# CLOSED on an unparseable file_path. Case-insensitive on the base name. Tested 2026-10-05 under
# Git Bash: see the test cases in Podium2_Change_Log.md (blocked and allowed lists).
#
# .claude/ is usually gitignored: this file does not travel with the repo. Keep a tracked copy
# (e.g. scripts/podium/protect-files.sh) and copy it into every new worktree's .claude/hooks/.

INPUT=$(cat)
FILE_PATH=$(printf '%s' "$INPUT" | sed -n 's/.*"file_path"[[:space:]]*:[[:space:]]*"\([^"]*\)".*/\1/p' | head -1)

# Normalize Windows separators (JSON-escaped \\ and plain \) so the rules below match either way
FILE_PATH="${FILE_PATH//\\\\//}"
FILE_PATH="${FILE_PATH//\\//}"

# Fail closed: the input names a file_path but we could not read it
if [[ -z "$FILE_PATH" ]] && [[ "$INPUT" == *file_path* ]]; then
  echo "Blocked: could not parse file_path from tool input (fail-closed, Podium 2 guardrail)" >&2
  exit 2
fi

BASE="${FILE_PATH##*/}"
BASE_L=$(printf '%s' "$BASE" | tr 'A-Z' 'a-z')

block() {
  echo "Blocked: $FILE_PATH matches protected rule '$1' (Podium 2 PreToolUse guardrail)" >&2
  exit 2
}

# Default protected rules — extend per-product below if needed.
# Tighten freely; loosen only with an explicit Orchestrator ruling recorded in the
# trigger spec, per the same rule Podium2_Product_Onboarding.md step 4 states for
# stack rules.
RE_CREDENTIALS='^\.?credentials(\.(json|ya?ml|toml|ini|xml))?$'
RE_SECRETS='^(.*\.)?secrets?(\.(json|ya?ml|toml|ini|env|txt))?$'

# (a) a .git path segment (VCS internals)
case "/$FILE_PATH/" in */.git/*) block ".git path segment" ;; esac
# (b) environment files: .env, .env.local, ...
[[ "$BASE_L" == .env* ]] && block ".env file"
# (c) credentials files by name
[[ "$BASE_L" =~ $RE_CREDENTIALS ]] && block "credentials file"
# (d) secrets files by name
[[ "$BASE_L" =~ $RE_SECRETS ]] && block "secrets file"
# (e) SSH private keys
[[ "$BASE_L" == id_rsa* || "$BASE_L" == id_ed25519* ]] && block "SSH key"
# (f) certificate and key files by extension
[[ "$BASE_L" == *.pem || "$BASE_L" == *.key ]] && block "key or certificate extension"

exit 0
