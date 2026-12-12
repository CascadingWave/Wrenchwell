namespace Wrenchwell.Modules.Config.Contracts;

/// <summary>
/// Run 15 R1 (REC-01, PD1; fork F1606): the one gate of the regulated_records pack over <see cref="IPackSwitches.IsActiveAsync"/>. Consulted only by
/// what the pack adds (the settings read, a level for a core signed kind, the content version stamped on a core signature, later rounds' new
/// refusals); existing signing, verify, as-signed, the signature lists and the print never read it.
/// </summary>
/// <remarks>The switch service is resolved at the first call (the signing services use this gate, and the switch service's observers and
/// blockers reach the signing services: resolving it in the constructor would be a cycle).</remarks>
public sealed class RegulatedRecordsPack(IServiceProvider services)
{
    public const string Code = "regulated_records";

    private IPackSwitches Switches => (IPackSwitches?)services.GetService(typeof(IPackSwitches)) ?? throw new InvalidOperationException("IPackSwitches is not registered.");

    /// <summary>The pack in force at the site (null: the organization switch).</summary>
    public Task<bool> IsOnAsync(Guid? siteId, CancellationToken ct = default) => Switches.IsActiveAsync(Code, siteId, ct);

    /// <summary>The pack in force at the organization or at any of <paramref name="siteIds"/>.</summary>
    public async Task<bool> IsOnAnywhereAsync(IEnumerable<Guid> siteIds, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(siteIds);
        if (await IsOnAsync(null, ct)) return true;
        foreach (var site in siteIds)
            if (await IsOnAsync(site, ct)) return true;
        return false;
    }
}

/// <summary>Run 15 R1 (REC-01, spec Pack D R1 4.1): the pack content version pinned by the switch in force.</summary>
public sealed record RegulatedRecordsContentVersionView(Guid Id, string Version, string? Citation, DateOnly EffectiveFrom, string? ContentStatus);

/// <summary>Run 15 R1 (REC-01): a notice version confirmed for the pack (at a switch-on or later).</summary>
public sealed record RegulatedRecordsNoticeConfirmationView(string Code, int Version);

/// <summary>Run 15 R1 (REC-01): the effective organization switch and its change reason.</summary>
public sealed record RegulatedRecordsSwitchView(string State, string? Reason, DateTimeOffset? Since, IReadOnlyList<Guid> SitesOn);

/// <summary>GET /regulated-records/settings (REC-01, spec Pack D R1 4.1): the notice in force, the pinned content version, the confirmed notices and the switch.</summary>
public sealed record RegulatedRecordsSettingsView(Guid PackId, string PackCode, string PackName, PackNoticeView? Notice, RegulatedRecordsContentVersionView? ContentVersion,
    IReadOnlyList<RegulatedRecordsNoticeConfirmationView> ConfirmedNotices, RegulatedRecordsSwitchView Switch)
{
    /// <summary>Run 15 R2 (F1605): the protected pack settings (device check, signing ranges) with the value in force and the drafts (the fleet settings row shape).</summary>
    public IReadOnlyList<PackSettingItem> Settings { get; init; } = [];

    /// <summary>Run 15 R2 (REC-17): the step-up mode of each pack record type in force today (strict by default).</summary>
    public IReadOnlyList<RegulatedRecordsStepUpModeView> StepUpModes { get; init; } = [];

    /// <summary>Run 15 R2 (REC-25-AC4): the holders of pack_records.sign without an unrevoked identity attestation.</summary>
    public IReadOnlyList<RegulatedRecordsSignerView> SignersWithoutAttestation { get; init; } = [];

    /// <summary>Run 15 R2 (REC-26): the e-signature certification register entry (null when none).</summary>
    public RegulatedRecordsCertificationLetterView? CertificationLetter { get; init; }

    /// <summary>Run 15 R4 (REC-53, RC2): every notice of the pack in force (the scope notice, the validation statement, the system definitions), by code.</summary>
    public IReadOnlyList<PackNoticeView> Notices { get; init; } = [];
}

/// <summary>Run 15 R2 (REC-17): the step-up mode of a record type in force today (strict unless an approved relaxed row is), and the next scheduled one.</summary>
public sealed record RegulatedRecordsStepUpModeView(string RecordTypeCode, string RecordTypeName, string Mode, DateOnly? EffectiveFrom, string? NextMode, DateOnly? NextEffectiveFrom);

/// <summary>Run 15 R2 (REC-25-AC4): a holder of pack_records.sign without an unrevoked identity attestation.</summary>
public sealed record RegulatedRecordsSignerView(Guid UserId, string Name);

/// <summary>Run 15 R2 (REC-26): the register entry of the e-signature certification type (null when none).</summary>
public sealed record RegulatedRecordsCertificationLetterView(Guid DocumentId, DateOnly EffectiveDate, string? HolderNote);
