# Checking an inspection copy (export or record packet)

Run 15 R3 (REC-36, REC-37). Use this when an inspector or auditor receives a copy and wants to check that no file in it
changed since Wrenchwell built it. Keys and file layout: `docs/api/export-schema-v1.md`.

## Offline recipe (an unprotected zip; needs `unzip`, `sha256sum` and `node`)

```sh
# 1 unpack into an empty folder
mkdir copy && cd copy && unzip -q ../wrenchwell-export.zip
# 2 turn the manifest "files" map (name -> sha256) into a sha256sum list, kept outside the copy
node -e 'const m=require(process.cwd()+"/manifest.json");for(const[n,h]of Object.entries(m.files))console.log(h+"  "+n)' > ../manifest.sha256
# 3 every line must say OK
sha256sum -c ../manifest.sha256
# 4 completeness (schema 1.1): counts, partial and the excluded reason codes
node -e 'const m=require(process.cwd()+"/manifest.json");console.log(m.schema_version,m.counts,"partial:",m.partial,m.excluded_reasons)'
# 5 no extra and no missing file (no output means the file lists agree)
find . -type f ! -path ./manifest.json | sed 's#^\./##' | sort | diff <(cut -d' ' -f3- ../manifest.sha256 | sort) -
```

Any `FAILED` line in step 3 or any output from step 5 means the copy changed: do not rely on it; ask for a new copy.
`partial: true` means records were left out; `excluded_reasons` names why (codes only).
`verify.json` / `signatures.csv` give each signature's `live_result` at the time the copy was built.

## Online check (the stored packet)

`POST /api/v1/packets/{id}/verify` (permission records.export) re-hashes the stored packet file against its stored
hash and every entry against `manifest.files`, and writes a `reporting.packet.hashes_verified` audit row. A packet whose
file expired (30 days) answers 410; another organization's id answers 404. For an export:
`POST /api/v1/exports/{id}/verify`.

A protected (encrypted) download is opened with its key or passphrase first; then run the recipe on the unpacked files.
