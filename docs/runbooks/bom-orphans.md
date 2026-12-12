# Asset parts list lines that name no part (fk_asset_bom_line_part)

Run 6 CO-R6-7 item 5 (CSE-R5-49). Audience: the administrator of an installed Wrenchwell database.

## Background

`app.asset_bom_line.part_id` links an asset parts-list line to a catalogue part. The foreign key `fk_asset_bom_line_part` was
added NOT VALID (M060) because a database upgraded from an earlier release may hold legacy part ids that name no part
("orphans"). M060 and M073 each try to VALIDATE the key; when orphans exist the migration does NOT fail, the key stays NOT
VALID and a NOTICE names the orphan count. A NOT VALID key is still enforced for every new or changed row; only the old rows
are unchecked. Nothing is deleted or changed automatically.

A fresh database has no orphans and the key is validated at once.

## 1. List the orphans of one organization (read-only)

Replace `<org_id>` with the organization's id. The query changes nothing.

```sql
-- read-only: parts list lines of one organization whose part_id names no part (same rows as reporting.v_bom_line_orphan_parts)
SELECT b.id AS bom_line_id, b.asset_id, b.part_id
FROM app.asset_bom_line b
WHERE b.org_id = '<org_id>'
  AND b.part_id IS NOT NULL
  AND NOT EXISTS (SELECT 1 FROM app.part p WHERE p.org_id = b.org_id AND p.id = b.part_id)
ORDER BY b.asset_id, b.id;
```

The same list is the view `reporting.v_bom_line_orphan_parts` (security invoker; as `ww_app` row-level security limits it to
the organization in context):

```sql
SELECT bom_line_id, asset_id, part_id FROM reporting.v_bom_line_orphan_parts WHERE org_id = '<org_id>';
```

## 2. Clean up (a person decides, line by line)

For each orphan line, an administrator of the organization opens the asset's parts list in the application and either links
the line to the right catalogue part or removes the part link (the line keeps its free-text description). Do not delete rows
with SQL and do not edit audit tables. Repeat step 1 until it returns no row for every organization.

## 3. Validate the key

When step 1 returns no row for any organization, validate the key once (as the database owner):

```sql
ALTER TABLE app.asset_bom_line VALIDATE CONSTRAINT fk_asset_bom_line_part;
```

Then check the key (step 4): `convalidated` is now `true`. If the statement fails with a foreign key violation, an orphan is left;
go back to step 1. A later migration also repeats the guarded VALIDATE, so an upgrade validates the key once the data is clean.

## 4. Check the key (any time)

```sql
-- read-only: is the key validated?
SELECT conname, convalidated FROM pg_constraint
WHERE conname = 'fk_asset_bom_line_part' AND conrelid = 'app.asset_bom_line'::regclass;
```

`convalidated = true`: nothing to do. `false`: orphans remain; start at step 1.
