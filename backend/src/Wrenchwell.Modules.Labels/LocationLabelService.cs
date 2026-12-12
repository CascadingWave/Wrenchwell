using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Modules.Labels.Contracts;
using Wrenchwell.Modules.Locations.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Labels;

/// <summary>Preview of location labels: the locations to label in one organization format.</summary>
public sealed record LocationLabelPreviewRequest(IReadOnlyList<Guid>? LocationIds, Guid FormatId);

/// <summary>Print of location labels: copies 1 to 20, output html (print-ready pages) or zpl (label printer).</summary>
public sealed record LocationLabelPrintRequest(IReadOnlyList<Guid>? LocationIds, Guid FormatId, int Copies = 1, string? Output = null);

/// <summary>One location label: the text printed (name, path, short code) and, when there is one, the encoded payload and its SVG.</summary>
public sealed record LocationLabelView(Guid LocationId, string Name, string Path, string? ShortCode, string? Payload, string? CodeSvg);

/// <summary>A selected location the format cannot print (a Code 128 format and no short code), listed with the reason, never dropped silently.</summary>
public sealed record LocationLabelSkipped(Guid LocationId, string Name, string Reason);

public sealed record LocationLabelPreview(LabelFormatView Format, PrintBranding Branding, IReadOnlyList<LocationLabelView> Labels, IReadOnlyList<LocationLabelSkipped> Skipped,
    string? Notice);

public sealed record LocationLabelPrintResult(string Output, string ContentType, string FileName, string Content, int Printed, IReadOnlyList<LocationLabelSkipped> Skipped,
    string? Notice);

/// <summary>
/// Run 7 R3 ONB-R7-3 (RB-10, BR-17, BR-18): labels for locations (rooms, areas, buildings), beside the asset labels of <see cref="LabelService"/>
/// and reusing its formats, renderer, branding and print documents. The printed text is the location name, its path and its short code;
/// the QR encodes the in-app address {PublicBaseUrl}/locations/{id} only when the installation's public base URL is set (otherwise no QR
/// and a notice naming the PublicBaseUrl setting: a bare id or a relative path is never encoded); a Code 128 format prints only locations
/// with a short code (the others are listed "No short code"; none printable answers 422 labels_none_selected). Preview needs labels.view and
/// print labels.create, each plus locations.view at the location's site: a location outside those sites answers the same 404 as a missing
/// one (or another organization's). There is no print record table (as for parts, Run 5 F9): one labels.location.printed audit event per
/// print request with the location ids, count, format, output and copies, never names. At most 500 locations and 1 to 20 copies per print.
/// </summary>
public sealed class LocationLabelService(
    AppDbContext db,
    IActorContext actor,
    IAccessEvaluator access,
    IAuditWriter audit,
    IClock clock,
    ILocationDirectory locations,
    ICodeRenderer codes,
    IPrintBranding branding,
    IOptions<LabelOptions> options)
{
    public const string PrintedAction = Run7OnboardingValues.LocationLabelPrinted;
    public const string NoneSelected = "labels_none_selected";
    public const string NoShortCode = "No short code";

    /// <summary>Request limits of the label screens (the part and bin label limits of Run 5): technical bounds, not business thresholds.</summary>
    public const int MaxLocations = 500;

    public const int MaxCopies = 20;

    private EffectiveAccess? _access;

    public async Task<LocationLabelPreview> PreviewAsync(LocationLabelPreviewRequest req, CancellationToken ct = default)
    {
        var ids = Selection(req.LocationIds);
        var format = await FormatAsync(req.FormatId, ct);
        var rows = await SelectAsync(ids, Actions.View, ct);
        var (labels, skipped) = Render(format, rows);
        return new LocationLabelPreview(format, await BrandingAsync(ct), labels, skipped, Notice(format));
    }

    public async Task<LocationLabelPrintResult> PrintAsync(LocationLabelPrintRequest req, CancellationToken ct = default)
    {
        var errors = new Dictionary<string, string[]>();
        var output = string.IsNullOrWhiteSpace(req.Output) ? LabelOutputs.Html : req.Output.Trim().ToLowerInvariant();
        if (output is not (LabelOutputs.Html or LabelOutputs.Zpl)) errors["output"] = ["Choose print-ready pages or ZPL."];
        if (req.Copies is < 1 or > MaxCopies) errors["copies"] = [$"Copies must be between 1 and {MaxCopies}."];
        if (req.LocationIds is { Count: > MaxLocations }) errors["locationIds"] = [$"Print at most {MaxLocations} location labels at a time."];
        if (errors.Count > 0) throw new ValidationException(errors);

        var ids = Selection(req.LocationIds);
        var format = await FormatAsync(req.FormatId, ct);
        if (output == LabelOutputs.Zpl && format.Kind != LabelKinds.LabelPrinter) throw new ValidationException("output", "ZPL is for label-printer formats. Choose a label-printer format or print-ready pages.");
        var rows = await SelectAsync(ids, Actions.Create, ct);
        var (labels, skipped) = Render(format, rows);
        if (labels.Count == 0) throw NothingPrintable();

        var printed = labels.Select(l => l.LocationId).ToList();
        var site = rows.Where(r => printed.Contains(r.Id)).Select(r => r.SiteId).Distinct().ToList();
        await audit.WriteAsync(new AuditEntry(PrintedAction, "location_label_print", Ids.New(), null, new
        {
            location_ids = printed, count = printed.Count, skipped_ids = skipped.Select(s => s.LocationId).ToList(), format_id = format.Id, output, copies = req.Copies,
        }, SiteId: site.Count == 1 ? site[0] : null), ct);

        var brand = await BrandingAsync(ct);
        var docFormat = DocumentFormat(format);
        var rendered = labels.Select(l => new RenderedLabel(l.LocationId, l.ShortCode ?? string.Empty, string.Empty, l.Name, l.Path, l.Payload ?? string.Empty, l.CodeSvg ?? string.Empty, false)).ToList();
        var stamp = clock.UtcNow.UtcDateTime.ToString("yyyyMMdd-HHmm", System.Globalization.CultureInfo.InvariantCulture);
        if (output == LabelOutputs.Zpl)
        {
            // one ZPL block per label and copy (ONB-R7-3-AC1), so each copy is a label of its own in the printer's queue
            var repeated = rendered.SelectMany(l => Enumerable.Repeat(l, req.Copies)).ToList();
            return new LocationLabelPrintResult(output, "text/plain; charset=utf-8", $"location-labels-{stamp}.zpl", LabelDocuments.Zpl(docFormat, brand, repeated, 1),
                labels.Count, skipped, Notice(format));
        }

        return new LocationLabelPrintResult(output, "text/html; charset=utf-8", $"location-labels-{stamp}.html", LabelDocuments.Html(docFormat, brand, rendered, req.Copies),
            labels.Count, skipped, Notice(format));
    }

    // ---------- internals ----------

    private sealed record LocationRow(Guid Id, string Name, string? ShortCode, Guid SiteId, string Path);

    private static CodedException NothingPrintable() =>
        new(422, NoneSelected, "None of the selected locations can be printed in this format. Choose locations with a short code, or a QR format.");

    private static List<Guid> Selection(IReadOnlyList<Guid>? requested)
    {
        var ids = (requested ?? []).Distinct().ToList();
        if (ids.Count == 0) throw new CodedException(422, NoneSelected, "Choose one or more locations to label.");
        if (ids.Count > MaxLocations) throw new ValidationException("locationIds", $"Print at most {MaxLocations} location labels at a time.");
        return ids;
    }

    // code review round 2 (5): only an absolute http(s) address is encoded; a relative or scheme-less value counts as not set
    private string? BaseUrl => options.Value.PublicBaseUrl?.Trim() is { Length: > 0 } b && Uri.TryCreate(b, UriKind.Absolute, out var u)
                               && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp) ? b.TrimEnd('/') : null;

    /// <summary>The QR payload: the location's in-app address on the installation's own public base URL; null without one (no QR then).</summary>
    public string? Payload(Guid locationId) => BaseUrl is { } b ? $"{b}/locations/{locationId}" : null;

    private string? Notice(LabelFormatView f) =>
        f.CodeKind == LabelKinds.Qr && BaseUrl is null
            ? "No QR code is printed: the installation's public address (setting Labels:PublicBaseUrl, or Notifications:PublicBaseUrl) is not set. The labels show the name, path and short code."
            : null;

    private (List<LocationLabelView> Labels, List<LocationLabelSkipped> Skipped) Render(LabelFormatView f, List<LocationRow> rows)
    {
        var labels = new List<LocationLabelView>();
        var skipped = new List<LocationLabelSkipped>();
        foreach (var r in rows)
        {
            if (f.CodeKind == LabelKinds.Code128)
            {
                if (string.IsNullOrWhiteSpace(r.ShortCode))
                {
                    skipped.Add(new LocationLabelSkipped(r.Id, r.Name, NoShortCode));
                    continue;
                }

                labels.Add(new LocationLabelView(r.Id, r.Name, r.Path, r.ShortCode, r.ShortCode, codes.Code128Svg(r.ShortCode)));
                continue;
            }

            var payload = Payload(r.Id);
            labels.Add(new LocationLabelView(r.Id, r.Name, r.Path, r.ShortCode, payload, payload is null ? null : codes.QrSvg(payload, f.QrErrorCorrection, f.QuietZoneModules)));
        }

        return (labels, skipped);
    }

    /// <summary>The format as the print documents use it for a location: the short code, name and path lines (and the licensee name when the format prints it).</summary>
    private static LabelFormatView DocumentFormat(LabelFormatView f) =>
        f with { FieldsPrinted = [.. new[] { "code", "name", "location" }.Concat(f.FieldsPrinted.Where(x => x == "licensee_name"))] };

    private async Task<PrintBranding> BrandingAsync(CancellationToken ct)
    {
        var h = await branding.PrintHeaderAsync(ct);
        return new PrintBranding(h.LicenseeDisplayName, h.LogoBase64 is { } b && h.LogoContentType is { } t ? $"data:{t};base64,{b}" : null);
    }

    private async Task<LabelFormatView> FormatAsync(Guid id, CancellationToken ct)
    {
        var f = await db.Set<LabelFormat>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == id && x.Active, ct) ?? throw new NotFoundException("Label format");
        return LabelService.View(f);
    }

    /// <summary>
    /// Every named location must exist in the organization and sit at a site where the caller holds labels.&lt;action&gt; and locations.view;
    /// otherwise the same 404 as a missing id (no hint whether another site or organization holds it). Order of the request kept.
    /// </summary>
    private async Task<List<LocationRow>> SelectAsync(List<Guid> ids, string action, CancellationToken ct)
    {
        var rows = await (from n in db.Set<LocationNode>().AsNoTracking()
                          join c in db.Set<LocationClosure>() on n.Id equals c.DescendantId
                          join s in db.Set<LocationNode>() on c.AncestorId equals s.Id
                          where ids.Contains(n.Id) && s.IsRoot && n.Status == "active" // code review round 1 (4): a closed location gets the same 404
                                // code review round 2 (4): and so does a location under a closed building, floor or site (any ancestor)
                                && !db.Set<LocationClosure>().Any(ac => ac.DescendantId == n.Id && db.Set<LocationNode>().Any(an => an.Id == ac.AncestorId && an.Status != "active"))
                          select new { n.Id, n.Name, n.ShortCode, n.ParentId, SiteId = s.Id }).ToListAsync(ct);
        if (rows.Count != ids.Count) throw new NotFoundException("Location");
        foreach (var r in rows)
        {
            if (!await AllowedAsync(Areas.Labels, action, r.SiteId, ct) || !await AllowedAsync(Areas.Locations, Actions.View, r.SiteId, ct)) throw new NotFoundException("Location");
        }

        var parents = await locations.PathTextsAsync(rows.Where(r => r.ParentId is not null).Select(r => r.ParentId!.Value), ct);
        var byId = rows.ToDictionary(r => r.Id);
        return ids.Select(id => byId[id])
            .Select(r => new LocationRow(r.Id, r.Name, string.IsNullOrWhiteSpace(r.ShortCode) ? null : r.ShortCode, r.SiteId,
                r.ParentId is { } p ? parents.GetValueOrDefault(p, string.Empty) : string.Empty))
            .ToList();
    }

    private async Task<bool> AllowedAsync(string area, string action, Guid siteId, CancellationToken ct)
    {
        if (!ActorKinds.IsEvaluated(actor.ActorKind)) return true;
        _access ??= await access.ForUserAsync(actor.ActorId, null, ct);
        return _access.HasForSite(area, action, siteId);
    }
}
