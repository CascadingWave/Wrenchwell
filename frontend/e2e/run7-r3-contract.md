# Run 7 R3 frontend contract (QA qa12, red first)

Binding for the Developer and for the red specs `*-r7-r3.spec.ts` and `e2e/run7-r3.spec.ts`. Sources: ONB-R7-1..8 (frontend parts and
acceptance), FunctionalSpec_Wrenchwell_Onboarding_v1 section 7 and 8, UI Standard sections 9 to 11, the components on disk at `ac8019a`.
Existing accessible names (page titles, h1, main buttons) are unchanged; everything below is ADDED. Selectors are role, label and text.

## Strings files (initial bundle 594.86 of 600 kB: nothing new may load at start-up)

Never add to `core/strings/labels.ts`, `core/strings/locations.ts`, `core/strings/assets.ts` (loaded by `shell/menu.ts`).
New lazy feature string files, one per feature (naming follows `strings-r7.ts`, `parts-r4-strings.ts`, `reports-strings-r4.ts`):

| File (new) | Export | Holds |
|---|---|---|
| `features/locations/locations-strings-r7.ts` | `locR7` | class library panel, Print labels and Export CSV on the locations and class lists |
| `features/labels/labels-strings-r7.ts` | `lblR7` | the location mode of the label print page |
| `features/assets/assets-strings-r7.ts` | `astR7` | Export CSV on the asset list |
| `features/imports/imports-strings-r7.ts` | `impR7` | column mapping state, "Columns mapped", the refusal fallback |
| `features/reports/reports-strings-r7.ts` | `rptR7` | first-steps card, queued exports, onboarding links |
| `features/scheduling/strings-r7.ts` (exists) | `pm7`/existing | "Download error file" |

Allowed small edits in lazy existing files: `core/strings/imports.ts` (`imp.kinds.users = 'People'`, the step 1 hint no longer says
"Column mapping is not in this release"; only `features/imports/*` imports it), `core/strings/admin.ts` ("Import people"; only the lazy
admin and account chunks import it), `features/reports/reports-strings-r4.ts:299` (people step note).

## Form keys (data-ww-form)

| Key | Screen | Note |
|---|---|---|
| `ast-class-library` | `/assets/classes` library panel | NEW form; Cancel clears the key |
| `import-step2` | `/imports/new/step/2` | EXISTING form; the mapping table lives inside it (no new form) |

First-steps card: no form (AC7). Location label mode: reuse the existing `data-ww-nodirty` format form of `label-print.ts` (same template,
no second `<form>` tag). Expected `MEASURED_FORMS` in `shell/form-keys.spec.ts`: **335 -> 336** (+ `ast-class-library`). If the
location mode is written as a separate template with its own nodirty form: 337 (disclose).

## Screens

### 1. Users list `/admin/users` (ONB-R7-1)
- New secondary link **Import people** (`a.ww-btn`, href `/imports/new?kind=users`) in the page head `.ww-actions`, beside the
  unchanged main action **Invite user**. Shown only with `users.create` AND `imports.create`; absent otherwise.

### 2. Import wizard `/imports/new`, `/imports/new/step/2` (ONB-R7-1, 5, 7)
- `?kind=users` preselects the template **People** (`imp.kinds.users`), when the server lists `users` with `canImport`.
- Step 1 hint no longer contains "Column mapping is not in this release".
- Step 2, form `import-step2`, file field **Upload CSV** (`#w2-file`) unchanged. After a file is chosen the browser reads the header row:
  - **Not needed** (every required column present by name, compared with `normalizeHeader` of `reports/header-map.ts`, or by an alias
    when the template view carries `columns[].aliases`; no unknown column): one status line `#w2-map` (role=status)
    **"The file's headers match the template. No column mapping is needed."**; no table; the upload body has NO `columnMap` key.
  - **Needs mapping**: `div.ww-banner.ww-banner--info[role=status]` with h3 **"Match the file's columns"**; a `table.ww-table` with
    caption **"Column mapping"**, header cells **"File column"**, **"Template column"**; one row per file header: `th[scope=row]` =
    the header as written, one `select.ww-select` with accessible name **"Template column for {header}"**, options value `''` text
    **"Ignore this column"** first, then each template column (value = column name). Auto-suggest: a header whose normalised name (or
    alias) equals a template column is preselected; others start at Ignore.
  - Next ("Next", the frame's primary) is disabled while blocked, with the reason in text (frame `primaryDisabledReason`):
    **"Map a file column to each required column: {list}."** (list = missing required names, comma separated) or
    **"Two file columns fill {column}. Choose one."**
  - Upload body: `{ kind, fileName, contentBase64, columnMap }`; `columnMap` = `{ "<header as written>": "<template column>" }` for
    every header not set to Ignore (ignored headers are left out).
  - "Use the same mapping" (AC6) is a SHOULD for this round (not pinned by a unit spec; disclosed).
- Refusal under the file field (`#w2-e`, the field gets `aria-invalid="true"`): a 422 with `errors.file` shows that text; a 422 with a
  `code` and `detail` and no `errors` (old shape, `column_map_invalid`, `import_too_large`, `import_file_too_large`) shows the
  `detail`. Never the generic "could not be checked" text when the server sent a detail.
- Cancel on step 2 with a file chosen asks in the app dialog; Leave and discard clears the dirty key `import-step2`.

### 3. Import batch `/imports/:id` (ONB-R7-5)
- When `columnMap` is non-null: a section with h2 **"Columns mapped"** and a `dl`: `dt` = file header, `dd` = template column.
  Absent when `columnMap` is null or missing.

### 4. Onboarding `/reports/imports-exports/onboarding` (ONB-R7-1, ONB-R7-3)
- People step: the existing link **Invite on Users** stays; a second link **Import people** (href `/imports/new?kind=users`).
  NOTE: the existing test `onboarding.spec.ts` PLT54_AC3 asserts `not.toMatch(/Import (people|users)/i)`: the Developer amends it
  (ONB-R7-1 reverses D20 on purpose; same as `imports-exports.spec.ts:45`). QA did not edit it.
- A committed `locations`, `assets` or `parts` step shows a link **Print labels** (accessible name **"Print labels for {step label}"**)
  to `/locations/labels`, `/assets/labels`, `/parts/labels`.

### 5. Asset classes `/assets/classes` (ONB-R7-2, ONB-R7-6)
- Page head `.ww-actions`: existing **Criticality scale** and main action **Add class** unchanged; new secondary button
  **Add from library** (`aria-expanded`, `aria-controls="cls-lib"`), shown with `asset_classes.view`. The library is read
  (`GET /asset-classes/library`) only when the panel opens; opening writes nothing.
- Panel `section.ww-card#cls-lib` with h2 **"Starter class library"**, intro text, and `form[data-ww-form="ast-class-library"]`:
  - one `fieldset` per server group, `legend` = group name;
  - one checkbox per entry, accessible name = entry name (label text), the description beside it;
  - state `present`: checkbox disabled, chip `ww-status ww-status--neutral` **"Already in your classes"**; `retired`: disabled, chip
    **"Retired class with this name"**; `available`: enabled;
  - submit button **Add selected classes** (primary), disabled with the reason in text **"Choose at least one class."** while none is
    picked; without `asset_classes.create` disabled with **"Read only for your role. Ask an administrator or planner to add classes."**
    (9.4, `aria-describedby`);
  - **Cancel** closes the panel and clears the dirty key `ast-class-library`.
  - Submit: `POST /asset-classes/library/add { codes }` with `X-Client-Operation-Id`; result banner `ww-banner--info` role=status,
    h3 **"Classes added"**, text **"Added: {names}."** and, when any, **"Skipped: {name} (already in your classes), {name} (retired
    class with this name), {code} (not in the library)."**; the class list reloads. A 422 shows the server's `detail` in a
    `role=alert` banner.
- **Export CSV** button (`button.ww-btn`) shown only with `asset_classes.export`: `GET /api/v1/asset-classes/export.csv` with the applied
  `q`, `status` and `includeRetired=true` when the status filter is retired. Saved through a blob link; a 422 (`export_too_large`) shows
  the server's `detail` in a `role=alert` banner and saves no file.

### 6. Locations `/locations` (ONB-R7-3, ONB-R7-6)
- With `labels.create`: each tree node (`.ww-node`) gets a checkbox with accessible name **"Select {node label}"** (the link text, for
  example "Select Northgate Plant (NG1)"); a page-head button **Print labels**, disabled with **"Select one or more locations."** while
  nothing is selected; pressed, it navigates to `/locations/labels?ids=<id>,<id>` (selection order).
- **Export CSV** (`button.ww-btn`) shown only with `locations.export`: `GET /api/v1/locations/export.csv` (`q`, `siteId` when the
  session narrows a site, `includeRetired=true` when "Show closed" is applied). Same refusal rule as 5.

### 7. Location labels `/locations/labels` (ONB-R7-3)
- Route in `locations.routes.ts`, declared BEFORE `locations/:id`: path `locations/labels`, title **"Location labels - Wrenchwell"**,
  guard `needs('labels.create')`, lazy `loadComponent` of `features/labels/label-print` (a location mode of the same page family).
- h1 **"Print location labels"**; breadcrumb Locations > Labels; no "Label print records" card, no "Reprint with reason".
- Reads `GET /labels/formats`; ids from `?ids=`. No ids: empty state **"No locations selected"** with link **Open locations** (`/locations`).
- Format select **Select format**, **Copies** (hint **"Labels per location, 1 to 20."**), Output radios for a label printer as today.
- **Print preview** posts `POST /labels/locations/preview { locationIds, formatId }`; response
  `{ labels:[{ locationId, name, path, shortCode, payload, codeSvg }], skipped:[{ locationId, name, reason }], notice }`.
  Tiles show name, path and short code; skipped rows listed under h3 **"Not printed"** as **"{name}: {reason}"** (never dropped);
  `notice` (for example the missing PublicBaseUrl) in a `ww-banner--info` role=status.
- **Print** (primary) posts `POST /labels/locations/print { locationIds, formatId, copies, output }` (copies a number); `zpl` downloads
  the file, `html` opens print; notice **"Labels sent to print: {n} locations."**. A 422 shows the server's detail or field messages in
  the existing `#lbl-error` banner.

### 8. Asset list `/assets` (ONB-R7-6)
- **Export CSV** (`button.ww-btn`) beside **Print labels for selection**, shown only with `assets.export`:
  `GET /api/v1/assets/export.csv` with the applied list filters (`q`, `status`, `classId`, `siteId`, `includeRetired=true` when Show
  retired is applied). Same refusal rule as 5.

### 9. Home `/` (ONB-R7-4)
- A **First steps** card ABOVE both Home branches (role dashboard and card page), only when `session.canOnAllSites('imports.administer')`;
  otherwise no request to `/onboarding/first-steps` and no card. Component in a lazy file of `features/reports/` (Home chunk).
- `section.ww-card` labelled by its h2 **"First steps"**, inside `<details open>`; the summary shows **"{n} of 9 done"**;
  an `ol` with one `li` per step in server order; each row: the step label (link to the server's `link` when present), a
  `ww-status` chip **Done** (success) / **To do** (neutral) / **Blocked** (warning), the count when above 0, and for a blocked step
  **"Needs {needs}"** and no link.
- Step labels: site **Add a site**, classes **Add asset classes**, locations **Add locations**, assets **Add assets**, labels
  **Print labels**, people **Invite people**, schedules **Set up a PM schedule**, mail **Set up mail**, import_sequence
  **Finish the import sequence**.
- All nine done: no card. Read fails (500 or timeout): the card shows **"First steps could not be loaded."** and a **Try again** button
  inside the card only; no `role=alert` banner; Home tiles and h1 (organization name) unchanged.

### 10. PM import `/scheduling/pm/import` (ONB-R7-7)
- Preview with row errors: button **Download error file** -> `GET /api/v1/scheduling/pm/import/{batchId}/error-file`; absent when the
  preview has no error.
- A size refusal (422 `import_too_large` / `import_file_too_large` with `detail`, `errors.file`) shows under the file field (`#pi-file-e`);
  with no `errors` the `detail` is shown there.

### 11. Queued report exports (ONB-R7-8): viewer `/reports/catalog/:code`, saved list `/reports/saved`, saved run `/reports/saved/:id`
- The existing **Download CSV** keeps its name. When the export route answers **202** with a `ReportExportView`
  `{ id, state, title, rowCount, requestedAt, finishedAt, expiresAt, failureCode, message, fileLink }`, no file is saved and a
  `ww-banner--info` role=status shows h2 **"Export queued"** and **"This export has {rows} rows, so it is prepared in the background. You
  can leave this page; it is listed under My exports in the Report catalog."**, then a status row: title, chip with the state word
  (queued **Queued**, running **Being prepared**, ready **Ready**, failed **Failed**, cancelled **Cancelled**, expired **Expired**),
  **Check status** (`GET /reports/exports/{id}`), **Cancel export** while queued (`POST /reports/exports/{id}/cancel`), and when ready
  **Download export** (`GET /reports/exports/{id}/file`) with **"Available until {date}"**; failed shows the server `message`.
- The old text "need a queued export, which is not offered yet" is never shown.
- Report catalog `/reports/catalog`: a section with h2 **"My exports"** (`GET /reports/exports`) when the access flag `exportCsv`
  (or `export`) is true: a table captioned **"My exports"** with Report, Rows, Requested, State and the same row actions; empty text
  **"No queued exports."**.

## Ambiguities decided by QA (to confirm at Gate 4)
1. Location selection lives on the TREE nodes (the list has no flat table unless filtered); the filtered results table may also carry
   checkboxes (not pinned).
2. The export buttons are buttons with a blob download (refusal visible), not `<a href download>` like Parts (a refusal there is
   invisible).
3. Alias auto-suggest needs `columns[].aliases` on `ImportTemplateView` (the server keeps aliases in `IImportColumnAliases` only);
   until it is sent, an alias header is "Needs mapping" with the alias preselected only if the Developer exposes it. Pinned by one spec.
4. The location preview response field names (`labels`, `skipped`, `notice`) follow `R3LocationLabelTests`; tile fields
   (`name`, `path`, `shortCode`, `codeSvg`) mirror the asset preview.
5. "Needs {needs}" uses the server's `needs` text as sent (the integration test expects it to contain "scheduling create").
6. The existing catalog/saved export routes answer 202 above `queue_rows` (ReportingEndpointsR7Exports.Accepted); the UI therefore
   needs no separate "Queue export" button.
