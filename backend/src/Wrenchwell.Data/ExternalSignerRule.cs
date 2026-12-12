namespace Wrenchwell.Data;

/// <summary>
/// Run 15 R4 (REC-52, PD14, RS-4; spec Pack D R4 4.6): a sign-only external account gives no Part 11 style signature while the regulated records
/// pack is on, unless the protected pack setting regulated_records.allow_external_signers_part11 (off by default, drafted by one administrator and
/// approved by another) allows it. A simple-level slot is unchanged. Checked at signing (403), at slot assignment and at account creation (422).
/// </summary>
public static class ExternalSignerRule
{
    public const string Code = "external_signer_part11_refused";
    public const string Text = "A sign-only external account cannot give a Part 11 style signature.";
    public const string SettingKey = "regulated_records.allow_external_signers_part11";

    /// <summary>The pure rule: refused only for a sign-only account at part11 with the pack on and the setting off.</summary>
    public static bool Refuses(bool isSignOnly, string level, bool packOn, bool allowPart11) =>
        isSignOnly && packOn && !allowPart11 && level == PolicyAckRules.Part11;

    /// <summary>The protected setting in force at <paramref name="siteId"/> (null: the organization) on <paramref name="day"/> (default false).</summary>
    public static async Task<bool> AllowedAsync(AppDbContext db, Guid? siteId, DateOnly day, CancellationToken ct) =>
        (await PackSettingReads.ResolveAsync(db, PolicyDocumentsQuery.PackCode, siteId, SettingKey, day, ct)).Bool;
}
