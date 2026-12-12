namespace Wrenchwell.Modules.Inventory.Contracts;

/// <summary>
/// Run 15 R8 (FDA-56, RC2, RC6; spec Pack D R8 4.8): the person-only guard of the calibration writers at a site where a pack that owns the
/// instrument's records is on. The calibration service calls every registered guard at the head of a write, before anything is changed; a guard
/// that refuses writes ONE required refusal row in its own unit (an unwritable row is a 500, never a clean refusal) and throws the 403. Where no
/// guard applies the core keeps today's behaviour. Generic: the core never names the pack.
/// </summary>
public interface ICalibrationWriteGuard
{
    /// <summary>
    /// Refuses a non-person caller of <paramref name="action"/> on <paramref name="targetId"/> at <paramref name="siteId"/>: 403
    /// regulated_action_person_only for a record write, 403 protected_attribute_person_only for the instrument flag (<paramref name="attribute"/>).
    /// </summary>
    Task EnsurePersonAsync(string action, Guid siteId, Guid targetId, bool attribute, CancellationToken ct = default);
}

/// <summary>Run 15 R8 (FDA-56): the actions the calibration writers name to the guard (the refusal row's action code).</summary>
public static class CalibrationWriteActions
{
    public const string Record = "calibration.record";
    public const string Edit = "calibration.edit";
    public const string SetInstrument = "asset.measuring_instrument";
}

/// <summary>
/// Run 15 R8 (FDA-48, spec 3.3): the facility columns the calibration CSV appends at the END where a pack that asks for them is on at the filtered
/// site (existing consumers' columns never move). Implemented by the pack module; none registered (or none answering true) keeps the eleven columns.
/// </summary>
public interface ICalibrationExportIdentity
{
    Task<bool> AppliesAsync(Guid siteId, CancellationToken ct = default);
}
