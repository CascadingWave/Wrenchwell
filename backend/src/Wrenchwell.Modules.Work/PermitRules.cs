using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// Run 9 R5 (PEN-34, D15, K532): the pure rules of permit template versions and of a permit issued under a version, shared by the template
/// service, the order's permit panel and the permit service: body validation, the stored JSON shapes, the view, and how a permit starts
/// (pending while a required signer slot is unsigned, otherwise current at once for the version's maximum duration).
/// </summary>
public static partial class PermitRules
{
    public const int MaxMinutes = 527040; // one leap year, ck permit_template_version
    public const int MaxLeads = 10;
    public const int MaxFields = 50;
    public const int MaxSlots = 10;
    public const int MaxRetentionMonths = 1200;
    public const int MaxLabel = 200;
    public const int MaxMeaning = 200;
    public const int MaxSignerRole = 60;
    public const int MaxTextValue = 1000;
    public const int MaxStalenessMinutes = 1440; // ck_permit_template_version_offline_staleness_range (M120)
    public const int MaxRetentionDays = 36600; // ck_permit_template_version_retention_days (M120)
    public const int MaxProgramReviewMonths = 60; // ck_permit_template_version_program_review_months (M120)
    public const int OfflineReasonMin = 10;
    public const int OfflineReasonMax = 500;
    private const int Conflict = 409;

    /// <summary>Run 12 R2 (S17e): datetime (ISO 8601 with an offset, stored UTC) and person (a user id) join the Run 9 kinds.</summary>
    public static readonly string[] FieldTypes = ["text", "number", "date", "choice", PermitR12Rules.KindDatetime, PermitR12Rules.KindPerson];
    public static readonly string[] EarlyCloseModes = ["block", "reason"];

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    [GeneratedRegex("^[a-z][a-z0-9_]{0,59}$")]
    private static partial Regex KeyPattern();

    /// <summary>Validates the version body and copies it onto <paramref name="v"/> (422 with the field errors, nothing changed when invalid).</summary>
    public static void Apply(PermitTemplateVersion v, SavePermitTemplateVersion req)
    {
        var errors = new Dictionary<string, string[]>();
        if (req.MaxDurationMinutes is not { } max || max < 1 || max > MaxMinutes) errors["maxDurationMinutes"] = [$"Give the maximum duration in minutes (1 to {MaxMinutes})."];
        var early = string.IsNullOrWhiteSpace(req.EarlyClose) ? null : req.EarlyClose.Trim();
        if (early is not null && !EarlyCloseModes.Contains(early)) errors["earlyClose"] = ["Choose block or reason."];
        if (req.MinWaitMinutes is { } w && (w < 1 || (req.MaxDurationMinutes is { } m && w > m))) errors["minWaitMinutes"] = ["The minimum wait is 1 minute up to the maximum duration."];
        if ((req.MinWaitMinutes is null) != (early is null)) errors["earlyClose"] = ["A minimum wait names what an early close does (block or reason), and the reverse."];
        var leads = (req.ReminderLeadMinutes ?? []).ToList();
        if (leads.Count > MaxLeads || leads.Any(l => l < 1 || (req.MaxDurationMinutes is { } mm && l > mm)) || leads.Distinct().Count() != leads.Count)
            errors["reminderLeadMinutes"] = [$"Give up to {MaxLeads} different reminder lead times, each 1 minute up to the maximum duration."];
        if (req.RetentionMonths is < 1 or > MaxRetentionMonths) errors["retentionMonths"] = [$"Use 1 to {MaxRetentionMonths} months, or leave it empty."];
        var fields = (req.FieldsSchema ?? []).ToList();
        if (fields.Count > MaxFields) errors["fieldsSchema"] = [$"Keep to {MaxFields} fields."];
        var keys = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < fields.Count; i++)
        {
            var f = fields[i];
            if (f.Key is null || !KeyPattern().IsMatch(f.Key) || !keys.Add(f.Key)) errors[$"fieldsSchema[{i}].key"] = ["Give each field a different lower-case key."];
            if (string.IsNullOrWhiteSpace(f.Label) || f.Label.Trim().Length > MaxLabel) errors[$"fieldsSchema[{i}].label"] = [$"Give the field a label (up to {MaxLabel} characters)."];
            if (f.Type is null || !FieldTypes.Contains(f.Type)) errors[$"fieldsSchema[{i}].type"] = ["Choose text, number, date, choice, datetime or person."]; // Run 12 Gate 4 (CR2-6): all six kinds
            if (f.Type == "choice" && (f.Choices is null || f.Choices.Count == 0 || f.Choices.Any(string.IsNullOrWhiteSpace)))
                errors[$"fieldsSchema[{i}].choices"] = ["A choice field lists its choices."];
            // Run 12 R2 (S17 b e): required_when names a field and a value list; role_code is a role template code (person kind only)
            if (f.RequiredWhen is { } when && !IsCondition(when)) errors[$"fieldsSchema[{i}].requiredWhen"] = ["A condition names field_key and equals or in."];
            if (f.RoleCode is { } rc && (!KeyPattern().IsMatch(rc) || f.Type != PermitR12Rules.KindPerson))
                errors[$"fieldsSchema[{i}].roleCode"] = ["A role code belongs to a person field and is a lower-case code."];
            if (f.StarterLabel is { Length: > MaxLabel }) errors[$"fieldsSchema[{i}].starterLabel"] = [$"Keep the starter label to {MaxLabel} characters."];
        }

        // Run 12 R2 (S17d): the anchor names a datetime post_sign field of this version; the condition is {field_key, equals | in[]}
        var anchor = string.IsNullOrWhiteSpace(req.AnchorField) ? null : req.AnchorField.Trim();
        if (anchor is not null && !fields.Any(f => f.Key == anchor && f.Type == PermitR12Rules.KindDatetime && f.PostSign == true))
            errors["anchorField"] = ["The anchor names a date and time field entered after signing."];
        if (req.MinWaitCondition is { } cond && !IsCondition(cond)) errors["minWaitCondition"] = ["A condition names field_key and equals or in."];
        var cancelRole = string.IsNullOrWhiteSpace(req.CancelSignerRole) ? null : req.CancelSignerRole.Trim();
        if (cancelRole is not null && !KeyPattern().IsMatch(cancelRole)) errors["cancelSignerRole"] = ["Use a lower-case role code."];
        if (req.OfflineStalenessMinutes is < 1 or > MaxStalenessMinutes) errors["offlineStalenessMinutes"] = [$"Use 1 to {MaxStalenessMinutes} minutes."];
        if (req.OfflineStartAllowed == true && req.OfflineStalenessMinutes is null)
            errors["offlineStalenessMinutes"] = ["An offline start names how old the cached status may be (minutes)."];
        var offlineReason = string.IsNullOrWhiteSpace(req.OfflineReason) ? null : req.OfflineReason.Trim();
        if (offlineReason is { Length: < OfflineReasonMin or > OfflineReasonMax })
            errors["offlineReason"] = [$"Give the reason in {OfflineReasonMin} to {OfflineReasonMax} characters."];
        if (req.RetentionDays is < 1 or > MaxRetentionDays) errors["retentionDays"] = [$"Use 1 to {MaxRetentionDays} days, or leave it empty."];
        if (req.RetentionDays is not null && req.RetentionMonths is not null) errors["retentionDays"] = ["Give the retention in months or in days, not both."];
        if (req.ProgramReviewMonths is < 1 or > MaxProgramReviewMonths) errors["programReviewMonths"] = [$"Use 1 to {MaxProgramReviewMonths} months, or leave it empty."];

        var slots = (req.SignerSlots ?? []).ToList();
        if (slots.Count > MaxSlots) errors["signerSlots"] = [$"Keep to {MaxSlots} signer slots."];
        var numbers = new HashSet<int>();
        for (var i = 0; i < slots.Count; i++)
        {
            var s = slots[i];
            if (s.SlotNo is not { } n || n < 1 || n > MaxSlots || !numbers.Add(n)) errors[$"signerSlots[{i}].slotNo"] = [$"Number the slots 1 to {MaxSlots}, each once."];
            if (string.IsNullOrWhiteSpace(s.Meaning) || s.Meaning.Trim().Length > MaxMeaning) errors[$"signerSlots[{i}].meaning"] = [$"Say what the signature means (up to {MaxMeaning} characters)."];
            if (s.SignerRole is { } r && (string.IsNullOrWhiteSpace(r) || r.Trim().Length > MaxSignerRole)) errors[$"signerSlots[{i}].signerRole"] = [$"Keep the signer role to {MaxSignerRole} characters."];
            if (s.RoleCode is { } sr && !KeyPattern().IsMatch(sr)) errors[$"signerSlots[{i}].roleCode"] = ["Use a lower-case role code."];
            if (s.SignerField is { } sf && !fields.Any(f => f.Key == sf && f.Type == PermitR12Rules.KindPerson && f.PostSign != true))
                errors[$"signerSlots[{i}].signerField"] = ["The signer field names a person field of this version."];
        }

        if (errors.Count > 0) throw new ValidationException(errors);
        v.MaxDurationMinutes = req.MaxDurationMinutes!.Value;
        v.MinWaitMinutes = req.MinWaitMinutes;
        v.EarlyClose = early;
        v.CancelRequiresSignature = req.CancelRequiresSignature ?? false;
        v.ReminderLeadMinutes = [.. leads.OrderByDescending(l => l)];
        v.RetentionMonths = req.RetentionMonths;
        v.FieldsSchema = JsonSerializer.Serialize(fields.Select(f => new PermitFieldDef(f.Key, f.Label!.Trim(), f.Type, f.Required ?? false,
            f.Type == "choice" ? f.Choices!.Select(c => c.Trim()).ToList() : null, f.PostSign == true ? true : null, f.Locked == true ? true : null,
            f.RequiredWhen is null ? null : JsonNode.Parse(f.RequiredWhen.ToJsonString()) as JsonObject, f.RoleCode, f.CountsEntrants == true ? true : null, f.StarterLabel)), Web);
        v.SignerSlots = JsonSerializer.Serialize(slots.OrderBy(s => s.SlotNo).Select(s => new PermitSlotDef(s.SlotNo, s.Meaning!.Trim(), s.SignerRole?.Trim(), s.Required ?? true,
            s.RoleCode, s.SignerField)), Web);
        v.AnchorField = anchor;
        v.MinWaitCondition = req.MinWaitCondition?.ToJsonString();
        v.CancelSignerRole = cancelRole;
        v.DurationRequired = req.DurationRequired ?? false;
        v.OfflineStartAllowed = req.OfflineStartAllowed ?? false;
        v.OfflineStalenessMinutes = req.OfflineStalenessMinutes;
        v.OfflineReason = offlineReason;
        v.RetentionDays = req.RetentionDays;
        v.ProgramReviewMonths = req.ProgramReviewMonths;
    }

    private static bool IsCondition(JsonObject c) => PermitR12Rules.Text(c["field_key"]) is not null && (c["equals"] is not null || c["in"] is JsonArray);

    /// <summary>The version's minimum-wait condition (null: always, spec 2.2).</summary>
    public static JsonObject? Condition(PermitTemplateVersion? v) => v?.MinWaitCondition is { } c ? JsonNode.Parse(c) as JsonObject : null;

    /// <summary>The body of a version as a draft request (the loader's comparison and copy).</summary>
    public static SavePermitTemplateVersion Body(PermitTemplateVersion v) => new(Fields(v), Slots(v), v.MaxDurationMinutes, v.MinWaitMinutes, v.EarlyClose,
        v.CancelRequiresSignature, v.ReminderLeadMinutes, v.RetentionMonths, null, v.AnchorField, Condition(v), v.CancelSignerRole, v.DurationRequired,
        v.OfflineStartAllowed, v.OfflineStalenessMinutes, v.OfflineReason, v.RetentionDays, v.ProgramReviewMonths);

    /// <summary>True when two versions carry the same content (fields, slots and every setting; state, dates and ids aside).</summary>
    public static bool SameContent(PermitTemplateVersion a, PermitTemplateVersion b) =>
        JsonSerializer.Serialize(Body(a), Web) == JsonSerializer.Serialize(Body(b), Web);

    public static List<PermitFieldDef> Fields(PermitTemplateVersion? v) => v is null ? [] : JsonSerializer.Deserialize<List<PermitFieldDef>>(v.FieldsSchema, Web) ?? [];

    public static List<PermitSlotDef> Slots(PermitTemplateVersion? v) => v is null ? [] : JsonSerializer.Deserialize<List<PermitSlotDef>>(v.SignerSlots, Web) ?? [];

    public static PermitTemplateVersionView View(PermitTemplateVersion v) => new(v.Id, v.PermitTemplateId, v.VersionNo, v.State, v.HardStop, Fields(v), Slots(v),
        v.MaxDurationMinutes, v.MinWaitMinutes, v.EarlyClose, v.CancelRequiresSignature, v.ReminderLeadMinutes, v.RetentionMonths, v.PublishedAt, v.RetiredAt, v.RowVersion,
        v.EffectiveFrom, v.AnchorField, Condition(v), v.CancelSignerRole, v.DurationRequired, v.OfflineStartAllowed, v.OfflineStalenessMinutes, v.OfflineReason,
        v.RetentionDays, v.ProgramReviewMonths);

    public static object Snapshot(PermitTemplateVersion v, string? templateName) => new
    {
        permit_template_id = v.PermitTemplateId, permit_template_name = templateName, version_no = v.VersionNo, state = v.State, max_duration_minutes = v.MaxDurationMinutes,
        min_wait_minutes = v.MinWaitMinutes, early_close = v.EarlyClose, cancel_requires_signature = v.CancelRequiresSignature, reminder_lead_minutes = v.ReminderLeadMinutes,
        retention_months = v.RetentionMonths, fields = Fields(v).Select(f => f.Key).ToArray(), slots = Slots(v).Select(s => s.SlotNo).ToArray(),
        retention_days = v.RetentionDays, anchor_field = v.AnchorField, cancel_signer_role = v.CancelSignerRole, duration_required = v.DurationRequired,
        offline_start_allowed = v.OfflineStartAllowed, offline_staleness_minutes = v.OfflineStalenessMinutes, program_review_months = v.ProgramReviewMonths,
        effective_from = v.EffectiveFrom,
    };

    /// <summary>A published version of an active template (422 on the field otherwise); the template it belongs to.</summary>
    public static async Task<(PermitTemplate Template, PermitTemplateVersion Version)> PublishedAsync(AppDbContext db, Guid? versionId, Guid? templateId,
        Dictionary<string, string[]> errors, CancellationToken ct)
    {
        if (versionId is not { } vid)
        {
            errors["permitTemplateVersionId"] = ["Choose the permit version."];
            return (null!, null!);
        }

        var v = await db.Set<PermitTemplateVersion>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == vid, ct);
        var t = v is null ? null : await db.Set<PermitTemplate>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == v.PermitTemplateId, ct);
        if (v is null || t is null || v.State != R5Values.VersionPublished || !t.Active || t.RetiredAt is not null)
        {
            errors["permitTemplateVersionId"] = ["Choose a published version of an active permit."];
            return (null!, null!);
        }

        if (templateId is { } tid && tid != t.Id) errors["permitTemplateVersionId"] = ["The version belongs to another permit template."];
        return (t, v);
    }

    /// <summary>The field values checked against the version's fields (required, type, choices); the stored JSON text, or null when none.</summary>
    /// <remarks>
    /// Run 12 R2 (S17 b c e): with <paramref name="draft"/> the required fields may stay empty (they are checked at signing, 422
    /// permit_field_required); a post_sign field is never a field value (it is an entry after signing); datetime is stored as the UTC instant and
    /// person as the user id (whether the user holds the field's role is the service's check).
    /// </remarks>
    public static string? FieldValues(PermitTemplateVersion v, JsonObject? values, Dictionary<string, string[]> errors, bool draft = false)
    {
        var fields = Fields(v);
        var given = values ?? [];
        foreach (var k in given.Select(kv => kv.Key).Where(k => fields.All(f => f.Key != k))) errors[$"fieldValues.{k}"] = ["This permit has no such field."];
        var stored = new JsonObject();
        foreach (var f in fields)
        {
            var node = given[f.Key!];
            var text = node is JsonValue jv && jv.TryGetValue<string>(out var str) ? str.Trim() : node?.ToJsonString();
            if (string.IsNullOrWhiteSpace(text) || text == "null")
            {
                if (f.Required == true && f.PostSign != true && !draft) errors[$"fieldValues.{f.Key}"] = [$"Enter {f.Label}."];
                continue;
            }

            if (f.PostSign == true)
            {
                errors[$"fieldValues.{f.Key}"] = [$"{f.Label} is entered after the permit is signed."];
                continue;
            }

            if (f.Type == PermitR12Rules.KindDatetime)
            {
                if (!PermitR12Rules.TryDateTime(text, out var at)) errors[$"fieldValues.{f.Key}"] = [$"{f.Label} is a date and time with its offset (ISO 8601)."];
                else stored[f.Key!] = at.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
                continue;
            }

            if (f.Type == PermitR12Rules.KindPerson)
            {
                if (!PermitR12Rules.TryPerson(text, out var user)) errors[$"fieldValues.{f.Key}"] = [$"Choose a person for {f.Label}."];
                else stored[f.Key!] = user.ToString("D");
                continue;
            }

            switch (f.Type)
            {
                case "number" when !decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out _):
                    errors[$"fieldValues.{f.Key}"] = [$"{f.Label} is a number."];
                    break;
                case "date" when !DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _):
                    errors[$"fieldValues.{f.Key}"] = [$"{f.Label} is a date (yyyy-MM-dd)."];
                    break;
                case "choice" when !(f.Choices ?? []).Contains(text):
                    errors[$"fieldValues.{f.Key}"] = [$"Choose {f.Label} from the list."];
                    break;
                case "text" when text.Length > MaxTextValue:
                    errors[$"fieldValues.{f.Key}"] = [$"Keep {f.Label} to {MaxTextValue} characters."];
                    break;
            }

            stored[f.Key!] = text;
        }

        return stored.Count == 0 ? null : stored.ToJsonString();
    }

    /// <summary>K532: pending while a required slot is unsigned (no times yet), otherwise current from now for the version's maximum duration.</summary>
    /// <remarks>Run 12 R2 (S17h): the end is the issue plus the planner's requested duration when one is set (never past the version maximum).</remarks>
    public static void Start(WorkOrderPermit p, PermitTemplateVersion v, DateTimeOffset now)
    {
        p.PermitTemplateVersionId = v.Id;
        if (ActivatesAtSigning(v))
        {
            p.Status = R5Values.PermitPending;
            p.IssuedAt = null;
            p.ExpiresAt = null;
            return;
        }

        p.Status = SignatureValues.PermitCurrent;
        p.IssuedAt = now;
        p.ExpiresAt = PermitR12Rules.ExpiresAt(now, p.RequestedDurationMinutes, v.MaxDurationMinutes);
    }

    /// <summary>The version has a required signer slot: its permits are pending until signed (the required fields are checked at signing).</summary>
    public static bool ActivatesAtSigning(PermitTemplateVersion v) => Slots(v).Any(s => s.Required == true);

    /// <summary>A site-local time of an instant as a refusal names it: "h:mm AM" and the zone's abbreviation (SAF-50 AC2, "10:30 AM CDT").</summary>
    public static string LocalTimeText(DateTimeOffset at, string siteTzId)
    {
        var zone = Wrenchwell.Modules.Tenancy.Contracts.SiteDateMath.ResolveZone(siteTzId);
        var local = TimeZoneInfo.ConvertTime(at, zone);
        return local.ToString("h:mm tt", CultureInfo.InvariantCulture) + " " + ClockInstantMath.Abbreviation(zone, at);
    }

    /// <summary>The permit is current: status current and not yet expired (read at read time, before any sweep).</summary>
    public static bool IsCurrent(WorkOrderPermit p, DateTimeOffset now) => p.Status == SignatureValues.PermitCurrent && p.ExpiresAt is { } e && e > now;

    /// <summary>
    /// Run 9 Gate 4 H5: the permit counted by the start gate at <paramref name="at"/>, the start's time: issued_at &lt;= at &lt; expires_at. A start at
    /// the database clock (<paramref name="backdated"/> false) needs the permit current; a back-dated start also counts a permit that was in force
    /// then and was cancelled (cancelled_at) or expired only after it. A pending permit (no issue time) never counts.
    /// </summary>
    public static bool CountsAt(WorkOrderPermit p, DateTimeOffset at, bool backdated)
    {
        if (p.IssuedAt is not { } issued || p.ExpiresAt is not { } expires || issued > at || expires <= at) return false;
        if (p.Status == SignatureValues.PermitCurrent) return true;
        if (!backdated) return false;
        return p.Status == SignatureValues.PermitExpired || (p.Status == SignatureValues.PermitCancelled && p.CancelledAt is { } cancelled && cancelled > at);
    }

    /// <summary>Run 9 Gate 4 L1: how long a status answer counts as verified: the staleness, never past the earliest expiry of a current permit.</summary>
    public static DateTimeOffset VerifiedUntil(DateTimeOffset now, int stalenessMinutes, IEnumerable<WorkOrderPermit> permits)
    {
        var until = now.AddMinutes(stalenessMinutes);
        foreach (var p in permits)
        {
            if (IsCurrent(p, now) && p.ExpiresAt is { } e && e < until) until = e;
        }

        return until;
    }

    public static JsonObject? ParseValues(string? json) => json is null ? null : JsonNode.Parse(json) as JsonObject;

    /// <summary>
    /// PEN-34-AC6: before the version's minimum wait has passed, an early close "block" refuses (409 with the earliest site-local time) and
    /// "reason" lets the cancel through with the reason given (true = cancelled early). A permit without a wait, or pending, is not early.
    /// </summary>
    public static async Task<bool> EnsureMinimumWaitAsync(AppDbContext db, WorkOrderPermit p, PermitTemplateVersion? v, Guid siteId, DateTimeOffset now, CancellationToken ct)
    {
        if (v?.MinWaitMinutes is not { } wait || p.Status != SignatureValues.PermitCurrent || p.IssuedAt is not { } issued) return false;
        var earliest = issued.AddMinutes(wait);
        if (now >= earliest) return false;
        if (v.EarlyClose == "block")
        {
            var local = await R5Reads.LocalTimeAsync(db, siteId, earliest, ct);
            throw new CodedException(Conflict, PermitR5Codes.MinimumWait, $"This permit can be closed from {local} (site time); its minimum wait has not passed.",
                new Dictionary<string, object?> { ["earliestCloseAt"] = earliest, ["earliestCloseLocal"] = local });
        }

        return true;
    }
}
