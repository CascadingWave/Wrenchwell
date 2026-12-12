using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Inventory.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Inventory;

/// <summary>
/// Run 15 R7 (FDA-32; spec Pack D R7 4.2; PD26, RC6): an instrument sent to a vendor for calibration. "At vendor" is not an asset status (INV-34
/// is not built): the instrument is set out of service (source calibration, reason key at_vendor, the text "At vendor: &lt;vendor&gt;" the scan
/// banner shows) through the person-only out-of-service step, and inventory.calibration.sent_out is audited once per episode. A person only
/// (any other caller is refused 403 with one required refusal row); inventory.edit at the instrument's site; another organization's instrument,
/// one at a site the caller cannot see and an unknown id answer the same 404; an asset that is not a measuring instrument is 422. Idempotent: an
/// instrument already at a vendor answers 200 with no second episode and no second row, reporting the open episode as it is (its vendor and
/// expected date, started false; Run 15 G4 OR37-2); one out of service for another reason is 409 instrument_not_at_vendor. The expected return
/// date is today at the site to two years ahead (OR37-3). Its return is the return gate's (the at-vendor rule).
/// </summary>
public sealed partial class CalibrationService
{
    private const int VendorMin = 2;
    private const int VendorMax = 200;
    private const int SendOutNoteMax = 500;

    public async Task<SendOutView> SendOutAsync(Guid assetId, SendOutBody body, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(body);
        if (!RegulatedActorGuard.IsAllowed(actor.ActorKind, actor.Source))
        {
            await refusals.WriteRequiredOrFailAsync(new AuditEntry(RegulatedActorGuard.RefusedEvent, "asset", assetId, null,
                new { actor_kind = ActorKinds.ToDb(actor.ActorKind), source = actor.Source, action = "send_out", subject_kind = "asset", asset_id = assetId, reason = "human_only", code = RegulatedActorGuard.Code }),
                ct);
            RegulatedActorGuard.Ensure(actor.ActorKind, actor.Source);
        }

        var (asset, site) = await InstrumentAsync(assetId, ct);
        await access.EnsureAsync(Actions.Edit, site.Id, "Asset", "Sending an instrument to a vendor needs the inventory edit permission at its site.", ct);
        var vendor = body.Vendor?.Trim();
        var errors = new Dictionary<string, string[]>();
        if (vendor is null || vendor.Length is < VendorMin or > VendorMax) errors["vendor"] = [$"Name the vendor in {VendorMin} to {VendorMax} characters."];
        var note = string.IsNullOrWhiteSpace(body.Note) ? null : body.Note.Trim();
        if (note is { Length: > SendOutNoteMax }) errors["note"] = [$"Keep the note to {SendOutNoteMax} characters."];
        // Run 15 G4 (OR37-3): the expected return date is not before today at the instrument's site and at most two years ahead (a sanity bound
        // of the form, not a regulatory number); it is stored in the regulated audit row and shown as the vendor's date
        if (errors.Count > 0) throw new ValidationException(errors);
        // OR19: a send-out that will START an episode (the instrument is not out of service now) checks the expected date BEFORE any state
        // change; a retry of an open at-vendor episode keeps answering it whatever date was typed (FX16-11). The check after SetByCheckAsync below
        // stays as the backstop for a status that changed in between (its refusal rolls the request's transaction back).
        var statusNow = await db.Set<Asset>().AsNoTracking().Where(a => a.Id == asset.Id).Select(a => a.Status).SingleAsync(ct);
        // OR38: only a LIVE instrument not already out of service starts an episode here; a retired or disposed one keeps its own refusal (409)
        if (statusNow is not (AssetStatuses.OutOfService or AssetStatuses.Retired or AssetStatuses.Disposed)) EnsureExpectedBack(body.ExpectedBack, support.TodayAt(site));
        var now = clock.UtcNow;
        var set = await outOfService.SetByCheckAsync(new OutOfServiceByCheck(asset.Id, OutOfServiceSources.Calibration, null, $"At vendor: {vendor}", null)
        {
            ReasonKey = CalibrationReasonKeys.AtVendor, EffectiveAt = now,
        }, ct);
        // Run 16 R4 (FX16-11, C4): a retry that starts no episode answers the open episode as stored (its vendor and expected date) whatever date
        // was typed; the expected-date bound applies to a NEW send-out only (checked after the idempotent branch; a refusal rolls the request's
        // transaction back, so no status event and no sent_out row remain)
        if (!set.Started) return await OpenAtVendorAsync(asset, ct); // Run 15 G4 (OR37-2)
        EnsureExpectedBack(body.ExpectedBack, support.TodayAt(site));
        await audit.WriteAsync(new AuditEntry(InventoryEvents.CalibrationSentOut, "asset", asset.Id, null,
            new
            {
                asset_id = asset.Id, asset = asset.Tag, vendor, expected_back = body.ExpectedBack, status_event_id = set.EventId, reason_key = CalibrationReasonKeys.AtVendor,
                sent_by = access.ActorId,
            }, note, site.Id), ct);
        return new SendOutView(asset.Id, AssetStatuses.OutOfService, CalibrationReasonKeys.AtVendor, vendor!, body.ExpectedBack, set.EventId, true);
    }

    private const int ExpectedBackMaxYears = 2; // Run 15 G4 (OR37-3): a sanity bound of the form

    private static void EnsureExpectedBack(DateOnly? expectedBack, DateOnly today)
    {
        if (expectedBack is { } back && (back < today || back > today.AddYears(ExpectedBackMaxYears)))
            throw new ValidationException("expectedBack", $"Give an expected return date from today to {ExpectedBackMaxYears} years ahead, or leave it empty.");
    }

    /// <summary>
    /// Run 15 G4 (OR37-2): no episode was started (the asset row is locked by SetByCheckAsync, so the reading is stable): the open episode is
    /// answered as it is: its vendor and expected date from its own sent_out row (never the ones typed in this request) and its status event,
    /// started false. An instrument out of service for any other reason (a breakdown, out of calibration) or not live is refused 409
    /// instrument_not_at_vendor: nothing is written and the at-vendor return rule does not apply to that episode.
    /// </summary>
    private async Task<SendOutView> OpenAtVendorAsync(Asset asset, CancellationToken ct)
    {
        var status = await db.Set<Asset>().AsNoTracking().Where(a => a.Id == asset.Id).Select(a => a.Status).SingleAsync(ct);
        AssetStatusEvent? opening = null;
        if (status == AssetStatuses.OutOfService)
        {
            // the opening event of the open episode, by the return gate's own rule (ReturnFactsAsync): the earliest of the newest run of out-of-service events
            var events = await db.Set<AssetStatusEvent>().AsNoTracking().Where(e => e.AssetId == asset.Id)
                .OrderByDescending(e => e.EffectiveAt).ThenByDescending(e => e.CreatedAt).ThenByDescending(e => e.Id).ToListAsync(ct);
            opening = events.TakeWhile(e => e.ToStatus == AssetStatuses.OutOfService).LastOrDefault();
        }

        if (opening is not { ReasonKey: CalibrationReasonKeys.AtVendor })
        {
            throw new CodedException(409, CalibrationR7Codes.NotAtVendor,
                $"{asset.Tag} is already out of service for another reason, so it was not marked as at a vendor. Return it to service first, then send it to the vendor.");
        }

        var sentOut = await db.Set<AuditEvent>().AsNoTracking()
            .Where(a => a.EntityType == "asset" && a.EntityId == asset.Id && a.Action == InventoryEvents.CalibrationSentOut)
            .OrderByDescending(a => a.Seq).Select(a => a.NewValue).ToListAsync(ct);
        var row = sentOut.Select(ParseObject).FirstOrDefault(o => (string?)o?["status_event_id"] is { } id && Guid.TryParse(id, out var g) && g == opening.Id);
        var vendor = row?["vendor"] is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<string>(out var s) ? s
            : opening.ReasonText is { } text && text.StartsWith(AtVendorPrefix, StringComparison.Ordinal) ? text[AtVendorPrefix.Length..] : opening.ReasonText ?? string.Empty;
        DateOnly? expected = row?["expected_back"] is System.Text.Json.Nodes.JsonValue e && e.TryGetValue<string>(out var es)
                             && DateOnly.TryParseExact(es, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d)
            ? d : null;
        return new SendOutView(asset.Id, AssetStatuses.OutOfService, CalibrationReasonKeys.AtVendor, vendor, expected, opening.Id, false);
    }

    private const string AtVendorPrefix = "At vendor: ";

    private static System.Text.Json.Nodes.JsonObject? ParseObject(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            return System.Text.Json.Nodes.JsonNode.Parse(json) as System.Text.Json.Nodes.JsonObject;
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }
}

/// <summary>
/// Run 15 R7 (FDA-32; spec 4.2; R6-RC2): the at-vendor rule of the return gate: an instrument sent to a vendor returns to service only with an
/// approved VENDOR record (provider set) approved at or after the send-out, carrying its certificate file, with a result of pass or adjusted.
/// The passing-calibration rule (R6) is asked as well; the first refusal wins.
/// </summary>
public sealed class AtVendorReturnRule : IReturnCalibrationRule
{
    public Task<string?> RefusalAsync(ReturnCalibrationFacts facts, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(facts);
        if (!facts.IsInstrument || facts.EpisodeReasonKey != CalibrationReasonKeys.AtVendor) return Task.FromResult<string?>(null);
        var last = facts.LatestApproved;
        var ok = last is not null && last.Result != Run5R4Values.ResultFail && last.Provider is not null && last.CertificateFileId is not null
                 && last.ApprovedAt is { } approved && facts.EpisodeStart is { } start && approved >= start;
        return Task.FromResult<string?>(ok ? null
            : "This instrument is at a vendor. Record the vendor's calibration with its certificate and approve it before the instrument returns to service.");
    }
}
