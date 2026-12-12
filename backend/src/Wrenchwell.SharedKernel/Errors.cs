namespace Wrenchwell.SharedKernel;

/// <summary>Base of the named domain errors; mapped to application/problem+json by the API (TA section 18).</summary>
public abstract class DomainException(string message) : Exception(message)
{
    public abstract int Status { get; }
    public abstract string ProblemType { get; }
    public virtual string Title => GetType().Name.Replace("Exception", string.Empty);

    /// <summary>A stable machine-readable code (Run 2, for example passkey_challenge_invalid); written as "code" when set.</summary>
    public virtual string? Code => null;

    /// <summary>Run 3: extra members of the problem body (for example "allowed", "reason", "current"); never overrides the standard ones.</summary>
    public virtual IReadOnlyDictionary<string, object?>? Extensions => null;
}

/// <summary>Run 2: an error with its own HTTP status and stable code (passkeys, Identity addendum 3.6).</summary>
public sealed class CodedException(int status, string code, string message, IReadOnlyDictionary<string, object?>? extensions = null) : DomainException(message)
{
    public override int Status => status;
    public override string ProblemType => "urn:wrenchwell:problem:" + code.Replace('_', '-');
    public override string Title => "Request refused";
    public override string? Code => code;
    public override IReadOnlyDictionary<string, object?>? Extensions => extensions;
}

/// <summary>Absent or belonging to another organization: identical body either way (no existence leak).</summary>
public sealed class NotFoundException(string entity) : DomainException($"{entity} was not found.")
{
    public string Entity { get; } = entity;
    public override int Status => 404;
    public override string ProblemType => "urn:wrenchwell:problem:not-found";
    public override string Title => "Not found";
}

public sealed class ValidationException : DomainException
{
    public ValidationException(string field, string message) : base(message)
    {
        Errors = new Dictionary<string, string[]> { [field] = [message] };
    }

    public ValidationException(IDictionary<string, string[]> errors, string message = "One or more fields are invalid.") : base(message)
    {
        Errors = new Dictionary<string, string[]>(errors);
    }

    public IReadOnlyDictionary<string, string[]> Errors { get; }
    public override int Status => 422;
    public override string ProblemType => "urn:wrenchwell:problem:validation";
    public override string Title => "Validation failed";
}

public sealed class ConflictException(string message, IReadOnlyDictionary<string, object?>? extensions = null) : DomainException(message)
{
    /// <summary>Run 12 R1d (SAF-16-AC7): an optional payload of the refusal (for example the current row version of a record changed meanwhile).</summary>
    public override IReadOnlyDictionary<string, object?>? Extensions => extensions;

    public override int Status => 409;
    public override string ProblemType => "urn:wrenchwell:problem:conflict";
    public override string Title => "Conflict";
}

/// <summary>A stale write (412). Run 3: <paramref name="current"/>, when given, is the record as it is now ("current" in the body; spec 2.6).</summary>
public sealed class ConcurrencyException(object? current = null) : DomainException("The record was changed by someone else. Reload and try again.")
{
    public override IReadOnlyDictionary<string, object?>? Extensions => current is null ? null : new Dictionary<string, object?> { ["current"] = current };
    public override int Status => 412;
    public override string ProblemType => "urn:wrenchwell:problem:concurrency";
    public override string Title => "Changed by someone else";
}

/// <summary>
/// A refusal (403). Run 9 R3-FIX2 R3d-2: a refusal decided inside a handler or service (not by a route's Requires) may name the permission it
/// refused (<paramref name="permission"/>, "area.action") and the site it was refused at; the pipeline records them on the
/// security.access_denied row (so repeated denials of a sensitive action raise the unauthorized-use alert) in place of the route's permission.
/// </summary>
public sealed class ForbiddenException(string message = "You do not have permission to do this.", string? permission = null, Guid? siteId = null, string? code = null)
    : DomainException(message)
{
    /// <summary>Run 15 R2 (REC-19): an optional stable code of a named refusal (signature_delegate_not_allowed); the problem type stays forbidden.</summary>
    public override string? Code => code;

    /// <summary>The refused permission ("area.action"), when the refusal names one; null means the route's own permission, if any.</summary>
    public string? Permission { get; } = permission;

    /// <summary>The site the permission was refused at, when the refusal was at a record's site.</summary>
    public Guid? SiteId { get; } = siteId;

    public override int Status => 403;
    public override string ProblemType => "urn:wrenchwell:problem:forbidden";
    public override string Title => "Forbidden";
}

public sealed class UnauthenticatedException(string message = "Sign in to continue.") : DomainException(message)
{
    public override int Status => 401;
    public override string ProblemType => "urn:wrenchwell:problem:unauthenticated";
    public override string Title => "Not signed in";
}

public sealed class RetentionBlockedException(string message, string? entityType = null, Guid? entityId = null) : DomainException(message)
{
    /// <summary>PLT-23 AC1: the record whose deletion was refused (null when the database guard refused it).</summary>
    public string? EntityType { get; } = entityType;

    public Guid? EntityId { get; } = entityId;

    public override int Status => 409;
    public override string ProblemType => "urn:wrenchwell:problem:retention-blocked";
    public override string Title => "Kept by retention";
}

/// <summary>
/// PLT-23 AC1 (R6d): a DELETE sent to a record's address. No record is ever deleted by a user, so the method is not
/// allowed (405, as before R6d); the answer now names the record's retention state and the refusal is audited.
/// </summary>
public sealed class DeleteNotAllowedException(string message, string entityType, Guid entityId) : DomainException(message)
{
    public string EntityType { get; } = entityType;

    public Guid EntityId { get; } = entityId;

    public override int Status => 405;
    public override string ProblemType => "urn:wrenchwell:problem:delete-refused";
    public override string Title => "Records are not deleted";
}

/// <summary>
/// PLT-23 AC1 (R6d): marks any refusal as a refused delete of a record, so the API records a security.delete_denied event
/// (for example an import asked to "replace", refused at the mode field with 422).
/// </summary>
public static class DeleteDenial
{
    public const string EntityTypeKey = "ww:delete_denied:type";
    public const string EntityIdKey = "ww:delete_denied:id";

    public static TException Mark<TException>(TException ex, string entityType, Guid entityId) where TException : Exception
    {
        ex.Data[EntityTypeKey] = entityType;
        ex.Data[EntityIdKey] = entityId;
        return ex;
    }
}

public sealed class OrgSuspendedException() : DomainException("This organization is not active. Contact your administrator.")
{
    public override int Status => 403;
    public override string ProblemType => "urn:wrenchwell:problem:org-suspended";
    public override string Title => "Organization not active";
}

public sealed class RateLimitedException(string message) : DomainException(message)
{
    public override int Status => 429;
    public override string ProblemType => "urn:wrenchwell:problem:rate-limited";
    public override string Title => "Too many attempts";
}

/// <summary>A tenant table was touched with no organization in context (PDM Decision 2, fail closed).</summary>
public sealed class TenantContextRequiredException() : DomainException("No organization is in context for this unit of work.")
{
    public override int Status => 500;
    public override string ProblemType => "urn:wrenchwell:problem:tenant-context-required";
    public override string Title => "TenantContextRequired";
}

/// <summary>
/// Run 15 R2 (PD10, F1620): a refusal whose required audit row could not be written. Always answered as a server error (500), never mapped from
/// the database error it carries (a check violation would otherwise read as a 409) and never as the refusal itself.
/// </summary>
public class RefusalNotRecordedException(string message, Exception? inner = null) : Exception(message, inner);
