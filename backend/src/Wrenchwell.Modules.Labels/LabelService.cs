using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Modules.Labels.Contracts;
using Wrenchwell.Modules.Locations.Contracts;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Labels;

public sealed class LabelOptions
{
    public const string Section = "Labels";

    /// <summary>
    /// The installation's own public address (for example https://cmms.example.com). When set, a QR label encodes
    /// {base}/a/{short code} so a phone's camera app opens the asset; when not set it encodes the bare short code,
    /// which the in-app scanner reads. Never an external domain (PLT-04): the licensee configures it.
    /// </summary>
    public string? PublicBaseUrl { get; set; }
}

/// <summary>
/// Labels and scanning (AST-24, AST-04 S5/S6, AST-05 S3, PLT-38): label formats, label candidates, preview, print and
/// reprint (one label print record and one audit event per asset, in the request's transaction), print records and the
/// scan resolver. A label encodes the asset's permanent short code, never the tag, so a label stays valid after a tag
/// change. Everything is organization-scoped (RLS plus the tenant filter); an asset outside the caller's site scope is
/// answered like a missing one (the R4 rule in AssetAccess).
/// </summary>
public sealed class LabelService(
    Wrenchwell.Modules.Assets.Contracts.IOutOfServiceService outOfService, // Run 12 R4 (SAF-58-AC1): the banner reason and since
    AppDbContext db,
    IActorContext actor,
    IAccessEvaluator access,
    IAuditWriter audit,
    IRetentionStamper stamper,
    IClock clock,
    RuleLookup rules,
    ILocationDirectory locations,
    ICodeRenderer codes,
    IPrintBranding branding,
    IOptions<LabelOptions> options,
    Wrenchwell.Modules.Inventory.Contracts.IInstrumentCalibration calibration, // Run 15 R7 (FDA-31): the instrument's calibration status
    Wrenchwell.Modules.Work.Contracts.IReleasePendingReader releases) // Run 15 R7 (FDA-31): the clean-and-release pending read (R6)
{
    public const string RecordType = "label_print";
    public const string PrintedAction = "label.printed";
    public const string ReprintedAction = "label.reprinted";

    private EffectiveAccess? _access;

    // ---------- formats ----------

    public async Task<IReadOnlyList<LabelFormatView>> FormatsAsync(CancellationToken ct = default) =>
        (await db.Set<LabelFormat>().Where(f => f.Active).OrderBy(f => f.Kind).ThenBy(f => f.Name).ToListAsync(ct)).Select(View).ToList();

    public static LabelFormatView View(LabelFormat f)
    {
        var cols = f.GridColumns ?? 1;
        var rows = f.GridRows ?? 1;
        var ml = f.Kind == LabelKinds.Sheet ? f.MarginLeftMm ?? 0m : 0m;
        var mt = f.Kind == LabelKinds.Sheet ? f.MarginTopMm ?? 0m : 0m;
        var gx = f.Kind == LabelKinds.Sheet ? f.GapXMm ?? 0m : 0m;
        var gy = f.Kind == LabelKinds.Sheet ? f.GapYMm ?? 0m : 0m;
        var w = f.Kind == LabelKinds.Sheet ? (f.PageWidthMm - 2 * ml - (cols - 1) * gx) / cols : f.PageWidthMm;
        var h = f.Kind == LabelKinds.Sheet ? (f.PageHeightMm - 2 * mt - (rows - 1) * gy) / rows : f.PageHeightMm;
        return new LabelFormatView(f.Id, f.Name, f.Kind, f.PageWidthMm, f.PageHeightMm, f.GridColumns, f.GridRows, f.CodeKind, f.FieldsPrinted, mt, ml, gx, gy,
            f.QrErrorCorrection, f.QuietZoneModules, decimal.Round(w, 2), decimal.Round(h, 2), f.Active);
    }

    // ---------- candidates (step 1 of scr-ast-label-print) ----------

    public async Task<LabelCandidates> CandidatesAsync(LabelSelection selection, bool showRetired, CancellationToken ct = default)
    {
        var max = await MaxAsync(ct);
        var rows = await SelectAsync(selection, Actions.View, max, strict: false, showRetired, ct);
        var total = rows.Count;
        rows = rows.Take(max).ToList();
        var last = await LastPrintsAsync(rows.Select(r => r.Id), ct);
        var items = rows.Select(r =>
        {
            var l = last.GetValueOrDefault(r.Id);
            return new LabelCandidate(r.Id, r.ShortCode, r.Tag, r.Name, r.Path, r.Status, l?.TagPrinted, l?.CreatedAt, l is not null && l.TagPrinted != r.Tag);
        }).ToList();
        return new LabelCandidates(items, total, total > max);
    }

    // ---------- preview and print ----------

    public async Task<LabelPreview> PreviewAsync(PreviewRequest req, CancellationToken ct = default)
    {
        var format = await FormatAsync(req.FormatId, ct);
        var rows = await SelectAsync(req.Selection, Actions.View, await MaxAsync(ct), strict: true, showRetired: true, ct);
        return new LabelPreview(format, await BrandingAsync(ct), await RenderAsync(format, rows, ct));
    }

    /// <summary>Alignment test page: the grid outlines of the format only; nothing is recorded.</summary>
    public async Task<string> AlignmentAsync(Guid formatId, CancellationToken ct = default)
    {
        var format = await FormatAsync(formatId, ct);
        return LabelDocuments.Html(format, await BrandingAsync(ct), [], 1, alignmentOnly: true);
    }

    public async Task<PrintResult> PrintAsync(PrintRequest req, CancellationToken ct = default)
    {
        var errors = new Dictionary<string, string[]>();
        var output = string.IsNullOrWhiteSpace(req.Output) ? LabelOutputs.Html : req.Output.Trim().ToLowerInvariant();
        if (output is not (LabelOutputs.Html or LabelOutputs.Zpl)) errors["output"] = ["Choose print-ready pages or ZPL."];
        if (req.Copies is < 1 or > 99) errors["copies"] = ["Copies must be between 1 and 99."];
        var reason = string.IsNullOrWhiteSpace(req.ReprintReason) ? null : req.ReprintReason.Trim();
        if (reason is { Length: > 300 }) errors["reprintReason"] = ["Keep the reason to 300 characters or fewer."];
        if (req.DeviceId is { Length: > 100 }) errors["deviceId"] = ["The device id is too long."];
        if (errors.Count > 0) throw new ValidationException(errors);

        var format = await FormatAsync(req.FormatId, ct);
        if (output == LabelOutputs.Zpl && format.Kind != LabelKinds.LabelPrinter) throw new ValidationException("output", "ZPL is for label-printer formats. Choose a label-printer format or print-ready pages.");
        var rows = await SelectAsync(req.Selection, Actions.Create, await MaxAsync(ct), strict: true, showRetired: true, ct);

        // a reprint carries a reason (scr-ast-label-print reprint dialog): an asset printed before needs one
        var last = await LastPrintsAsync(rows.Select(r => r.Id), ct);
        var reprinted = rows.Where(r => last.ContainsKey(r.Id)).ToList();
        if (reprinted.Count > 0 && reason is null)
        {
            throw new ValidationException("reprintReason",
                $"{reprinted.Count} of the selected assets already have a printed label ({string.Join(", ", reprinted.Take(5).Select(r => r.Tag))}). Reprint with a reason.");
        }

        var labels = await RenderAsync(format, rows, ct);
        var now = clock.UtcNow;
        var ids = new List<Guid>();
        foreach (var r in rows)
        {
            var isReprint = last.ContainsKey(r.Id);
            var record = new LabelPrintRecord
            {
                OrgId = db.ScopeOrgId ?? throw new TenantContextRequiredException(), Id = Ids.New(), AssetId = r.Id, LabelFormatId = format.Id,
                CodePrinted = r.ShortCode, TagPrinted = r.Tag, Copies = (short)req.Copies, ReprintReason = isReprint ? reason : null,
                ClientTime = req.ClientTime, DeviceId = string.IsNullOrWhiteSpace(req.DeviceId) ? null : req.DeviceId.Trim(),
            };
            db.Add(record);
            await db.SaveChangesAsync(ct);
            await stamper.StampAsync(RecordType, record.Id, now, ct);
            await audit.WriteAsync(new AuditEntry(isReprint ? ReprintedAction : PrintedAction, "label_print_record", record.Id, null,
                new { asset_id = r.Id, short_code = r.ShortCode, tag = r.Tag, format = format.Name, copies = req.Copies, output },
                isReprint ? reason : null, r.SiteId), ct);
            ids.Add(record.Id);
        }

        var brand = await BrandingAsync(ct);
        var stamp = now.UtcDateTime.ToString("yyyyMMdd-HHmm", System.Globalization.CultureInfo.InvariantCulture);
        return output == LabelOutputs.Zpl
            ? new PrintResult(ids, output, "text/plain; charset=utf-8", $"labels-{stamp}.zpl", LabelDocuments.Zpl(format, brand, labels, req.Copies))
            : new PrintResult(ids, output, "text/html; charset=utf-8", $"labels-{stamp}.html", LabelDocuments.Html(format, brand, labels, req.Copies));
    }

    // ---------- print records ----------

    public async Task<IReadOnlyList<LabelPrintRow>> RecordsForAssetAsync(Guid assetId, CancellationToken ct = default)
    {
        var rows = await SelectAsync(new LabelSelection([assetId], null), Actions.View, 1, strict: true, showRetired: true, ct);
        return await RecordsAsync(rows, ct);
    }

    public async Task<IReadOnlyList<LabelPrintRow>> RecordsForSelectionAsync(LabelSelection selection, CancellationToken ct = default)
    {
        var rows = await SelectAsync(selection, Actions.View, await MaxAsync(ct), strict: true, showRetired: true, ct);
        return await RecordsAsync(rows, ct);
    }

    private async Task<IReadOnlyList<LabelPrintRow>> RecordsAsync(List<AssetRow> assets, CancellationToken ct)
    {
        var ids = assets.Select(a => a.Id).ToList();
        var tags = assets.ToDictionary(a => a.Id, a => a.Tag);
        var records = await (from p in db.Set<LabelPrintRecord>()
                             join f in db.Set<LabelFormat>() on p.LabelFormatId equals f.Id
                             where ids.Contains(p.AssetId)
                             orderby p.CreatedAt descending
                             select new { p, FormatName = f.Name }).Take(500).ToListAsync(ct);
        var userIds = records.Select(r => r.p.CreatedBy).Distinct().ToList();
        var names = await db.Set<AppUser>().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        var latest = records.GroupBy(r => r.p.AssetId).ToDictionary(g => g.Key, g => g.First().p.Id);
        return records.Select(r => new LabelPrintRow(r.p.Id, r.p.AssetId, r.p.CreatedAt, names.GetValueOrDefault(r.p.CreatedBy, "Unknown"), r.FormatName, r.p.CodePrinted,
            r.p.TagPrinted, r.p.Copies, r.p.ReprintReason, latest[r.p.AssetId] == r.p.Id && r.p.TagPrinted != tags[r.p.AssetId])).ToList();
    }

    // ---------- scan resolve (AST-04 S5/S6, AST-24 S3/S5, AST-05 S3/S4) ----------

    /// <summary>
    /// The asset a scanned or typed code opens: the permanent short code first (a label always encodes it, also as
    /// {base}/a/{code}), then the current tag (a live asset before a retired one), then an old tag from the tag history.
    /// Another organization's code, an unknown code and an asset outside the caller's sites all answer the same 404.
    /// </summary>
    public async Task<ScanResult> ResolveAsync(string? code, CancellationToken ct = default)
    {
        var text = ExtractCode(code);
        if (text is null) throw new ValidationException("code", "Enter the code printed on the label.");
        var upper = text.ToUpperInvariant();
        var tag = NormalizeTag(text);

        string matched = ScanMatches.ShortCode;
        var asset = await db.Set<Asset>().Where(a => a.ShortCode.ToUpper() == upper).FirstOrDefaultAsync(ct);
        if (asset is null)
        {
            matched = ScanMatches.Tag;
            asset = await db.Set<Asset>().Where(a => a.TagNormalized == tag)
                .OrderBy(a => a.Status == AssetStatuses.Retired || a.Status == AssetStatuses.Disposed).ThenByDescending(a => a.UpdatedAt).FirstOrDefaultAsync(ct);
        }

        if (asset is null)
        {
            matched = ScanMatches.OldTag;
            var assetId = await db.Set<AssetTagHistory>().Where(h => h.TagNormalized == tag && h.ValidTo != null)
                .OrderByDescending(h => h.ValidTo).Select(h => (Guid?)h.AssetId).FirstOrDefaultAsync(ct);
            if (assetId is { } id) asset = await db.Set<Asset>().SingleOrDefaultAsync(a => a.Id == id, ct);
        }

        if (asset is null) throw new NotFoundException("Asset");
        var row = (await RowsAsync([asset], ct)).Single();
        if (!await AllowedAsync(Areas.Assets, Actions.View, row.SiteId, ct)) throw new NotFoundException("Asset");
        var last = await LastPrintsAsync([asset.Id], ct);
        var reprint = last.TryGetValue(asset.Id, out var l) && l.TagPrinted != asset.Tag;
        // Run 9 R5 (PEN-37-AC1, PEN-31-AC8, T8): the open holds of the asset and the instant they were read (the PEN-53 cache field)
        var holds = await R5Reads.HoldsAsync(db, R5Values.SubjectAsset, [asset.Id], ct);
        var episode = await outOfService.OpenEpisodeAsync(asset.Id, ct); // Run 12 R4 (SAF-58-AC1): null when in service
        // Run 13 R2 (FLT-30 AC4): each hold's who-to-call text (the pack setting its clearance rule names, in force at the site today)
        var contacts = new Dictionary<Guid, string?>();
        var holdIds = holds.Select(h => h.Id).ToList();
        foreach (var s in await db.Set<Hold>().AsNoTracking().Where(h => holdIds.Contains(h.Id) && h.ClearanceRuleSnapshot != null)
                     .Select(h => new { h.Id, h.SiteId, h.ClearanceRuleSnapshot }).ToListAsync(ct))
        {
            if (System.Text.Json.Nodes.JsonNode.Parse(s.ClearanceRuleSnapshot!) is System.Text.Json.Nodes.JsonObject snap && (string?)snap["contact_setting_key"] is { Length: > 0 } key
                && (string?)snap["pack_code"] is { Length: > 0 } pack)
                contacts[s.Id] = (await PackSettingReads.NowAsync(db, pack, s.SiteId, key, clock.UtcNow, ct)).Text is { Length: > 0 } contactText ? contactText : null;
        }

        var packFlags = (await Wrenchwell.Data.PackFlagReads.LiveAsync(db, [asset.Id], ct)).GetValueOrDefault(asset.Id) ?? []; // Run 15 R5 (FDA-05, spec 4.2)
        // Run 15 R7 (FDA-31; spec 4.1): the calibration status of a measuring instrument where a pack carrying a calibration profile is on at its site,
        // and whether a clean-and-release is pending where a pack shipping a release-gated template is on (null otherwise: nothing new with the pack off)
        string? calibrationStatus = null;
        if (asset.MeasuringInstrument && await CalibrationProfileReads.ForSiteAsync(db, row.SiteId, ct, clock.UtcNow) is not null)
            calibrationStatus = (await calibration.StatusAsync([asset.Id], ct)).GetValueOrDefault(asset.Id);
        bool? releasePending = await ReleaseGateTemplates.GatedPackOnAtSiteAsync(db, row.SiteId, ct, clock.UtcNow)
            ? (await releases.ForAssetsAsync([asset.Id], ct)).GetValueOrDefault(asset.Id)
            : null;
        return new ScanResult(asset.Id, asset.ShortCode, asset.Tag, asset.Name, asset.Status, row.Path, matched, reprint,
            [.. holds.Select(h => new ScanHoldView(h.Id, h.State, h.ReasonLabel, h.ReasonNote, h.StartedAt, contacts.GetValueOrDefault(h.Id)))], clock.UtcNow,
            await ProceduresAsync(asset.Id, row.SiteId, ct), episode?.Reason, episode?.Since)
        {
            PackFlags = [.. packFlags.Select(f => new ScanPackFlagView(f.Code, f.Label))],
            CalibrationStatus = calibrationStatus, ReleasePending = releasePending, // Run 15 R7 (FDA-31)
        };
    }

    /// <summary>
    /// Run 12 R1d (SAF-22-AC1, AC4; S28): the procedures linked to the asset (documents with a kind, open links), each with its revision in force;
    /// a caller without documents.view at the asset's site gets none. A procedure without an approved revision shows no revision number.
    /// </summary>
    private async Task<IReadOnlyList<ScanProcedureView>> ProceduresAsync(Guid assetId, Guid siteId, CancellationToken ct)
    {
        if (!await AllowedAsync(Areas.Documents, Actions.View, siteId, ct)) return [];
        var docs = (await R12Procedures.OfAssetsAsync(db, [assetId], ct)).Select(p => p.DocumentId).Distinct().ToList();
        if (docs.Count == 0) return [];
        var revisions = await R12Procedures.RevisionsAsync(db, docs, ct);
        var identifiers = await R12Procedures.IdentifiersAsync(db, docs, ct);
        var titles = await db.Set<Document>().AsNoTracking().Where(d => docs.Contains(d.Id)).ToDictionaryAsync(d => d.Id, d => d.Title, ct);
        return [.. docs.Select(d =>
        {
            var inForce = R12Procedures.InForce(revisions.Where(r => r.DocumentId == d));
            return new ScanProcedureView(d, identifiers.GetValueOrDefault(d) ?? titles.GetValueOrDefault(d, string.Empty), titles.GetValueOrDefault(d, string.Empty), inForce?.RevisionNo,
                inForce?.EffectiveDate, false);
        })];
    }

    /// <summary>The code part of a scanned payload: a URL of the form .../a/{code} gives {code}; anything else is the text itself.</summary>
    public static string? ExtractCode(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var text = raw.Trim();
        if (Uri.TryCreate(text, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp))
        {
            var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
            text = segments.Length >= 2 && segments[^2] == "a" ? Uri.UnescapeDataString(segments[^1]) : string.Empty;
        }

        text = text.Trim();
        return text.Length is 0 or > 100 ? null : text;
    }

    /// <summary>Same normalization as the asset module's tag rule (AST-05 S2): trimmed, inner spaces collapsed, lower case.</summary>
    public static string NormalizeTag(string tag) => System.Text.RegularExpressions.Regex.Replace(tag.Trim(), @"\s+", " ").ToLowerInvariant();

    /// <summary>The label payload: never the tag (a tag changes); the short code, as a URL on the installation's own address when one is configured.</summary>
    public string Payload(string shortCode)
    {
        var b = options.Value.PublicBaseUrl;
        return string.IsNullOrWhiteSpace(b) ? shortCode : $"{b.Trim().TrimEnd('/')}/a/{Uri.EscapeDataString(shortCode)}";
    }

    // ---------- internals ----------

    private sealed record AssetRow(Guid Id, string ShortCode, string Tag, string Name, Guid LocationId, string Status, Guid SiteId, string Path);

    private async Task<List<RenderedLabel>> RenderAsync(LabelFormatView f, List<AssetRow> rows, CancellationToken ct)
    {
        var last = await LastPrintsAsync(rows.Select(r => r.Id), ct);
        return rows.Select(r =>
        {
            var payload = f.CodeKind == LabelKinds.Code128 ? r.ShortCode : Payload(r.ShortCode);
            var svg = f.CodeKind == LabelKinds.Code128 ? codes.Code128Svg(payload) : codes.QrSvg(payload, f.QrErrorCorrection, f.QuietZoneModules);
            return new RenderedLabel(r.Id, r.ShortCode, r.Tag, r.Name, r.Path, payload, svg, last.TryGetValue(r.Id, out var l) && l.TagPrinted != r.Tag);
        }).ToList();
    }

    private async Task<PrintBranding> BrandingAsync(CancellationToken ct)
    {
        var h = await branding.PrintHeaderAsync(ct);
        return new PrintBranding(h.LicenseeDisplayName, h.LogoBase64 is { } b && h.LogoContentType is { } t ? $"data:{t};base64,{b}" : null);
    }

    private async Task<LabelFormatView> FormatAsync(Guid id, CancellationToken ct)
    {
        var f = await db.Set<LabelFormat>().SingleOrDefaultAsync(x => x.Id == id && x.Active, ct) ?? throw new NotFoundException("Label format");
        return View(f);
    }

    private Task<int> MaxAsync(CancellationToken ct) => rules.IntAsync(RuleSets.Operational, "page.max_size", ct);

    private async Task<Dictionary<Guid, LabelPrintRecord>> LastPrintsAsync(IEnumerable<Guid> assetIds, CancellationToken ct)
    {
        var ids = assetIds.Distinct().ToList();
        if (ids.Count == 0) return [];
        var rows = await db.Set<LabelPrintRecord>().Where(p => ids.Contains(p.AssetId)).ToListAsync(ct);
        return rows.GroupBy(p => p.AssetId).ToDictionary(g => g.Key, g => g.OrderByDescending(p => p.CreatedAt).ThenByDescending(p => p.Id).First());
    }

    /// <summary>
    /// The assets of a selection the caller may act on. strict: every named asset must exist and be in scope, else 404
    /// (no hint whether another organization holds it). A location selection takes the live assets of the subtree in scope.
    /// </summary>
    private async Task<List<AssetRow>> SelectAsync(LabelSelection sel, string action, int max, bool strict, bool showRetired, CancellationToken ct)
    {
        List<Asset> assets;
        if (sel.AssetIds is { Count: > 0 } named)
        {
            var ids = named.Distinct().ToList();
            if (ids.Count > max) throw new ValidationException("assetIds", $"Select at most {max} assets at a time.");
            assets = await db.Set<Asset>().Where(a => ids.Contains(a.Id)).ToListAsync(ct);
            if (strict && assets.Count != ids.Count) throw new NotFoundException("Asset");
            assets = [.. assets.OrderBy(a => ids.IndexOf(a.Id))];
        }
        else if (sel.LocationId is { } loc)
        {
            var site = await locations.SiteOfAsync(loc, ct) ?? throw new NotFoundException("Location");
            if (!await AllowedAsync(Areas.Labels, action, site, ct) || !await AllowedAsync(Areas.Assets, Actions.View, site, ct)) throw new NotFoundException("Location");
            var nodes = sel.IncludeBelow ? await locations.DescendantIdsAsync(loc, true, ct) : [loc];
            assets = await db.Set<Asset>().Where(a => nodes.Contains(a.LocationId) && (showRetired || (a.Status != AssetStatuses.Retired && a.Status != AssetStatuses.Disposed)))
                .OrderBy(a => a.TagNormalized).Take(max + 1).ToListAsync(ct);
        }
        else
        {
            if (strict) throw new ValidationException("assetIds", "Select one or more assets.");
            return [];
        }

        var rows = await RowsAsync(assets, ct);
        var allowed = new List<AssetRow>();
        foreach (var r in rows)
        {
            if (await AllowedAsync(Areas.Labels, action, r.SiteId, ct) && await AllowedAsync(Areas.Assets, Actions.View, r.SiteId, ct)) allowed.Add(r);
            else if (strict) throw new NotFoundException("Asset");
        }

        return allowed;
    }

    private async Task<List<AssetRow>> RowsAsync(IReadOnlyCollection<Asset> assets, CancellationToken ct)
    {
        var locIds = assets.Select(a => a.LocationId).Distinct().ToList();
        var paths = await locations.PathTextsAsync(locIds, ct);
        var sites = await (from c in db.Set<LocationClosure>()
                           join r in db.Set<LocationNode>() on c.AncestorId equals r.Id
                           where locIds.Contains(c.DescendantId) && r.IsRoot
                           select new { c.DescendantId, SiteId = r.Id }).ToListAsync(ct);
        var siteOf = sites.GroupBy(s => s.DescendantId).ToDictionary(g => g.Key, g => g.First().SiteId);
        return assets.Select(a => new AssetRow(a.Id, a.ShortCode, a.Tag, a.Name, a.LocationId, a.Status, siteOf.GetValueOrDefault(a.LocationId),
            paths.GetValueOrDefault(a.LocationId, "Unknown location"))).ToList();
    }

    private async Task<bool> AllowedAsync(string area, string action, Guid siteId, CancellationToken ct)
    {
        if (!ActorKinds.IsEvaluated(actor.ActorKind)) return true;
        _access ??= await access.ForUserAsync(actor.ActorId, null, ct);
        return _access.HasForSite(area, action, siteId);
    }
}
