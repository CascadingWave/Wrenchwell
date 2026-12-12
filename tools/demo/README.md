# Healthcare demo script

`healthcare-demo.mjs` walks the demo contract of the Run 13b R4 Functional Spec, section 10, through the API only.

## What it needs

- Node 20 or later. Built-in modules only: there is nothing to install.
- A running dev stack on a fresh database: migrations applied, dev seed loaded.
- The dev users' password file. The script reads the file, never prints the value and never stores it.

## Environment

| Variable | Purpose | Default |
|---|---|---|
| `WW_DEMO_BASE_URL` | Web origin of the stack (`/api` is proxied) | `http://127.0.0.1:4471` |
| `WW_DEMO_PASSWORD_FILE` | Path to the dev users' password file (required) | none |
| `WW_DEMO_STATE_DIR` | Folder for the authenticator keys of the demo's people, outside the repository | a `demo-state` folder beside the password file's folder |
| `WW_DEMO_LEDGER` | Where the ledger is written | `docs/demo/healthcare-demo-ledger.json` |

## Running it

```
node tools/demo/healthcare-demo.mjs            # steps 1 to 16
node tools/demo/healthcare-demo.mjs --smoke    # steps 1 to 13 (the QA smoke mode)
```

`--until N` stops after step N. It is meant for working on the script.

## Output

- One narrated line per step: `Step n: ...`.
- The final line: `requests R, failed F, named negatives hit N`. The `failed` count includes every status of 400 or above, so on a clean run it equals the named negatives hit (8 in the full run, 6 in smoke mode).
- Exit code 0 only when nothing failed except the named negatives, and each named negative answered its stated status.

## Ledger

`docs/demo/healthcare-demo-ledger.json` holds:

- the counts;
- the steps that were not demonstrable, with the reason;
- one entry per request: sequence, step, method, path, status, and for a named negative its name, expected status and code.

Ids, dates and the run stamp are masked, so the ledger stays the same from run to run.

## Structure

- Header comment: the contract and every adaptation to the product as built (A1 to A16).
- Ledger and request recorder: `call()`. It keeps one cookie jar per person, handles the XSRF token and the operation id, and checks named negatives.
- Sign-in: password, then authenticator enrolment or a code (RFC 6238), and invitation acceptance for invited people.
- Helpers: site dates in America/Chicago, multipart documents, work orders, closeout, pack records, slot signing, ZIP reading.
- Steps 1 to 16: each step is a `def(n, name, fn)` block.
- Run loop: stops at the first failure and writes the ledger.
