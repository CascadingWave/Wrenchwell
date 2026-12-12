namespace Wrenchwell.Modules.Mobile.Contracts;

/// <summary>
/// Audit event names of the Mobile module (Run 8, D34): three segments, written through IAuditWriter in the same
/// transaction as the change; payloads carry counts and ids only, never entry content, names or token material.
/// Every constant here must appear in docs/audit/event-catalog.md (structural registry test, MR8-07).
/// </summary>
public static class MobileEvents
{
    public const string DeviceRegistered = "mobile.device.registered";
    public const string DeviceUpdated = "mobile.device.updated";
    public const string DeviceRevoked = "mobile.device.revoked";
    public const string DeviceWipeRequested = "mobile.device.wipe_requested";
    public const string DeviceWipeAcknowledged = "mobile.device.wipe_acknowledged";
    public const string DeviceWipeConfirmed = "mobile.device.wipe_confirmed";
    public const string SessionIssued = "mobile.session.issued";
    public const string SessionRefreshed = "mobile.session.refreshed";
    public const string SessionRefreshReuseDetected = "mobile.session.refresh_reuse_detected";
    public const string SessionEnded = "mobile.session.ended";
    public const string SyncCompleted = "mobile.sync.completed";
    public const string QuarantineReceived = "mobile.quarantine.received";
    public const string QuarantineAccepted = "mobile.quarantine.accepted";
    public const string QuarantineRejected = "mobile.quarantine.rejected";
    public const string ConflictRaised = "mobile.conflict.raised";
    public const string ConflictResolved = "mobile.conflict.resolved";
    public const string PushRegistered = "mobile.push.registered";
    public const string PushUnregistered = "mobile.push.unregistered";
    public const string PushSettingsChanged = "mobile.push.settings_changed";
    public const string DocumentMarked = "mobile.document.marked";
    public const string DocumentUnmarked = "mobile.document.unmarked";
}
