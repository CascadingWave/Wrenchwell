using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Identity;

/// <summary>
/// Run 8 K8-136 F1 (CSE final review, signatures): the refusal POST /mobile/auth/refresh answers. Before K8-136 every
/// refusal was the same 401 (urn:wrenchwell:problem:unauthenticated, no code), so the phone could not tell a deactivated
/// person from an expired or ended session or an IP allow-list refusal, and handed every unsent entry - signatures
/// included, which are never replayed - to the quarantine. Now, ONLY for a caller who proved the refresh token (its hash
/// matched a stored token of the same device), the two cases where the person or the device is gone are named:
/// <c>user_deactivated</c> and <c>device_revoked</c> (still 401). Everything else stays the plain 401. The caller already
/// holds the token, so naming these two reveals nothing the token holder could not learn by signing in.
/// </summary>
public static class MobileRefreshRefusal
{
    public const string UserDeactivated = "user_deactivated";
    public const string DeviceRevoked = "device_revoked";

    /// <param name="userStatus">app_user.status of the token's session user (null when unknown).</param>
    /// <param name="deviceStatus">mobile_device.status of the token's device (null when unknown).</param>
    public static DomainException For(string? userStatus, string? deviceStatus)
    {
        if (deviceStatus is not null && deviceStatus != "active")
        {
            return new CodedException(401, DeviceRevoked, "This device can no longer sign in. Ask your administrator.");
        }

        if (userStatus == "deactivated")
        {
            return new CodedException(401, UserDeactivated, "This account is deactivated. Ask your administrator.");
        }

        return new UnauthenticatedException();
    }
}
