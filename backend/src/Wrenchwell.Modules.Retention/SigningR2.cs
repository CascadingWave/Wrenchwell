using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Retention;

/// <summary>
/// Run 15 R2 (REC-30, PD15, RC9; spec Pack D R2 4.6): the optional device check of a Part 11 signing. OFF by default (the pack setting
/// regulated_records.signing_device_check ships "off": zero behaviour change); a setting drafted by one administrator and approved by another
/// (PackSiteSettingService) per site or for the organization. Mode "ranges": the caller's address must be inside one of
/// regulated_records.signing_ranges (an IPv4-mapped address normalized first); no address or outside = 403 signature_device_not_allowed. Mode
/// "registered_devices": the session must be a mobile session of an ACTIVE registry device (a browser session carries none, F1637/RC9). Read
/// only; checked only while the regulated records pack is on at the record's site. The refusal names its reason (outside_ranges, no_address,
/// no_registered_device, device_not_active) and is never a failed attempt. One organization's setting never reaches another (RLS).
/// </summary>
public sealed class SigningDeviceCheck(AppDbContext db, IClock clock, IActorContext actor, ISignatureStepUp stepUp, RegulatedRecordsPack pack) : ISigningDeviceCheck
{
    public const string ModeKey = "regulated_records.signing_device_check";
    public const string RangesKey = "regulated_records.signing_ranges";
    public const string ModeOff = "off";
    public const string ModeRanges = "ranges";
    public const string ModeRegisteredDevices = "registered_devices";

    /// <summary>R1+R2 review fix (item 2): a caller without a readable session (null) has no registry device (registered_devices refuses it).</summary>
    public async Task EnsureAsync(Guid siteId, SigningSession? session, CancellationToken ct)
    {
        if (!await pack.IsOnAsync(siteId, ct)) return;
        var now = clock.UtcNow;
        var mode = (await PackSettingReads.NowAsync(db, RegulatedRecordsPack.Code, siteId, ModeKey, now, ct)).Text ?? ModeOff;
        if (mode == ModeRanges)
        {
            var ranges = (await PackSettingReads.NowAsync(db, RegulatedRecordsPack.Code, siteId, RangesKey, now, ct)).Value as JsonArray ?? [];
            if (actor.SourceAddress is not { } address) throw Refused(mode, SigningR2Codes.DeviceNoAddress);
            if (!Inside(address, ranges.Select(r => r is JsonValue v && v.TryGetValue<string>(out var s) ? s : null).OfType<string>())) throw Refused(mode, SigningR2Codes.DeviceOutsideRanges);
            return;
        }

        if (mode == ModeRegisteredDevices)
        {
            var (device, active) = session is null ? ((Guid?)null, false) : await stepUp.SessionDeviceAsync(session.Id, ct);
            if (device is null) throw Refused(mode, SigningR2Codes.DeviceNoRegisteredDevice);
            if (!active) throw Refused(mode, SigningR2Codes.DeviceNotActive);
        }
    }

    /// <summary>Whether <paramref name="address"/> is inside one of <paramref name="ranges"/> (CIDR; a bare address is a one-address range).</summary>
    public static bool Inside(IPAddress address, IEnumerable<string> ranges)
    {
        ArgumentNullException.ThrowIfNull(address);
        ArgumentNullException.ThrowIfNull(ranges);
        var ip = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
        foreach (var raw in ranges)
        {
            var text = raw.Trim();
            if (IPNetwork.TryParse(text, out var network) && network.Contains(ip)) return true;
            if (IPAddress.TryParse(text, out var single) && (single.IsIPv4MappedToIPv6 ? single.MapToIPv4() : single).Equals(ip)) return true;
        }

        return false;
    }

    private static CodedException Refused(string mode, string reason) =>
        new(403, SigningR2Codes.DeviceNotAllowed, SigningR2Codes.DeviceNotAllowedText, new Dictionary<string, object?> { ["reason"] = reason, ["mode"] = mode });
}

/// <summary>
/// Run 15 R1+R2 review fix (item 1; REC-30, REC-25-AC4, PD13, PD15): the two Part 11 signer checks of the slot path (RecordSigningCore.VerifyAsync
/// and RecordSignatureService.SignCoreAsync) for the record paths that call the signing ceremony directly (the record-level sign route and the
/// procedure header approval): at Part 11 only, the device check (off by default; the pack on at the site) and, while the regulated records pack
/// is on at the site, the identity attestation backstop (403 signature_identity_unverified). Both run before the ceremony, so neither is a
/// failed attempt; the caller audits the refusal (F1620).
/// </summary>
public sealed class Part11SignerChecks(AppDbContext db, IActorContext actor, ISignatureStepUp stepUp, ISigningDeviceCheck devices, RegulatedRecordsPack pack,
    PackRecordAccess access, IClock clock) : Wrenchwell.Modules.Retention.Contracts.IPart11SignerChecks
{
    /// <summary>The device check, then the shared signer check (<see cref="EnsureSignerAsync"/>), at Part 11 only.</summary>
    public async Task EnsureAsync(string level, Guid siteId, CancellationToken ct)
    {
        if (level != Wrenchwell.Modules.Retention.Contracts.PackSignatureLevels.Part11) return;
        var session = actor.SessionId is { } sid ? await stepUp.SessionAsync(sid, ct) : null;
        await devices.EnsureAsync(siteId, session, ct);
        await EnsureSignerAsync(level, siteId, ct);
    }

    /// <summary>
    /// Run 15 G4 (CSE-1): the one shared signer check of every Part 11 signing path: the identity attestation backstop (PD13, REC-25-AC4), then
    /// the external-signer refusal (PD14, REC-52). Part 11 with the regulated records pack on at the site only; read only.
    /// </summary>
    public async Task EnsureSignerAsync(string level, Guid siteId, CancellationToken ct = default)
    {
        if (level != Wrenchwell.Modules.Retention.Contracts.PackSignatureLevels.Part11 || !await pack.IsOnAsync(siteId, ct)) return;
        if (!await db.Set<Wrenchwell.Data.Entities.UserIdentityAttestation>().AsNoTracking().AnyAsync(a => a.UserId == actor.ActorId && a.RevokedAt == null, ct))
            throw new CodedException(403, Wrenchwell.Modules.Retention.Contracts.RecordSigningCodes.IdentityUnverified,
                Wrenchwell.Modules.Retention.Contracts.RecordSigningCodes.IdentityUnverifiedText);
        await RecordSigningCore.EnsureExternalSignerAsync(db, pack, clock, await access.SignOnlyAccountAsync(ct) is not null, level, siteId, 403, ct);
    }
}

/// <summary>
/// Run 15 R2 (REC-27, RC4; spec Pack D R2 3.4): the layout key slot_templates maps a slot number to the role template codes that may sign it
/// ({"1": ["reviewer"], "2": ["approver"]}); validated by PackManifestValidation. A slot with an entry is signed only by a person holding one of
/// its templates by ASSIGNMENT at the record's site now (delegation never counts).
/// </summary>
internal static class SlotTemplates
{
    public const string Key = "slot_templates";

    public static IReadOnlyList<string> Of(PackLayout? layout, int slotNo) =>
        layout?.Json[Key] is JsonObject o && o[slotNo.ToString(System.Globalization.CultureInfo.InvariantCulture)] is JsonArray a
            ? [.. a.Select(x => x is JsonValue v && v.TryGetValue<string>(out var s) ? s : null).OfType<string>()]
            : [];
}
