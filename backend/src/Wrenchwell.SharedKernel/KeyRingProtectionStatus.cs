namespace Wrenchwell.SharedKernel;

/// <summary>
/// C-15 (D7): whether the Data Protection key ring is encrypted at rest with the licensee's certificate. Encrypted is
/// false when no certificate is configured (Warning says which setting); Problem is set when a configured certificate
/// cannot be used, and the host then refuses to start. Never carries a password or key material.
/// </summary>
public sealed record KeyRingProtectionStatus(bool Encrypted, string? Warning, string? Problem);
