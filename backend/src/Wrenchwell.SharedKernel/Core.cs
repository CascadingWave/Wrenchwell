namespace Wrenchwell.SharedKernel;

/// <summary>The one place ids are minted: UUIDv7, time-ordered (PDM Decision 1).</summary>
public static class Ids
{
    public static Guid New() => Guid.CreateVersion7();

    public static bool IsVersion7(Guid id) => id.Version == 7;
}

/// <summary>Reserved actor ids (D13). Used for created_by of system seed rows and job actions.</summary>
public static class SystemActor
{
    /// <summary>The reserved system actor (a fixed UUIDv7 constant).</summary>
    public static readonly Guid Id = Guid.Parse("01900000-0000-7000-8000-000000000001");
    public const string Name = "Wrenchwell system";
}

public interface IClock
{
    DateTimeOffset UtcNow { get; }
}

public sealed class SystemClock : IClock
{
    // PostgreSQL stores microseconds; truncating here keeps hashed values identical after a round trip.
    public DateTimeOffset UtcNow
    {
        get
        {
            var now = DateTimeOffset.UtcNow;
            return new DateTimeOffset(now.Ticks - (now.Ticks % 10), TimeSpan.Zero);
        }
    }
}

public enum ActorKind
{
    User,
    ServiceAccount,
    SystemJob,
    Operator,
    Ai,

    /// <summary>Run 3 R3a (SF-20, F46): the anonymous contact of a request on the public pages; audited with no actor id, source public.</summary>
    Contact,

    /// <summary>Run 4 R1a (PLT-60, Addendum D14): an automation rule acting as a system actor; audited actor_kind 'rule' (M046 widens the CHECK). Not evaluated: the rule engine limits every action to the rule's sites and the creator's verbs itself (fork K7).</summary>
    Rule,
}

public static class ActorKinds
{
    public static string ToDb(ActorKind kind) => kind switch
    {
        ActorKind.User => "user",
        ActorKind.ServiceAccount => "service_account",
        ActorKind.SystemJob => "system_job",
        ActorKind.Operator => "operator",
        ActorKind.Ai => "ai",
        ActorKind.Contact => "contact",
        ActorKind.Rule => "rule",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    /// <summary>
    /// Run 4 R4 (M049, PMS-18, fork K61): the record-only actor kind of a row created by a CSV import (pm_schedule and
    /// pm_change_proposal created_actor_kind). Not an <see cref="ActorKind"/>: the audit row of an import keeps its real actor
    /// (the committing user) with audit source "import_batch"; audit.audit_event.actor_kind does not accept it.
    /// </summary>
    public const string Import = "import";

    /// <summary>
    /// True for actors whose permissions are evaluated (people and service accounts, PLT-20). System jobs, the operator
    /// console and AI hooks are not: callers that skip checks for "system" actors must test this, never "not a user",
    /// so a service account never inherits the system actor's unlimited site scope.
    /// </summary>
    public static bool IsEvaluated(ActorKind kind) => kind is ActorKind.User or ActorKind.ServiceAccount;
}

/// <summary>
/// Who is acting and for which organization, resolved once per request or unit of work. The organization always comes
/// from the authenticated principal (or a worker's explicit per-organization loop), never from a request parameter.
/// </summary>
public interface IActorContext
{
    Guid? OrgId { get; }
    Guid ActorId { get; }
    ActorKind ActorKind { get; }
    string ActorName { get; }
    Guid RequestId { get; }
    Guid? SessionId { get; }
    System.Net.IPAddress? SourceAddress { get; }
    string Source { get; }

    /// <summary>PLT-17: the approver a delegate acted for, set when a check was satisfied only through a delegation.</summary>
    string? OnBehalfOfName => null;

    /// <summary>PLT-22 AC8: the client operation id of the request (X-Client-Operation-Id), recorded on its audit rows.</summary>
    string? ClientOperationKey => null;
}

/// <summary>Mutable actor context, scoped per request or per unit of work.</summary>
public sealed class ActorContext : IActorContext
{
    public Guid? OrgId { get; set; }
    public Guid ActorId { get; set; } = SystemActor.Id;
    public ActorKind ActorKind { get; set; } = ActorKind.SystemJob;
    public string ActorName { get; set; } = SystemActor.Name;
    public Guid RequestId { get; set; } = Ids.New();
    public Guid? SessionId { get; set; }
    public System.Net.IPAddress? SourceAddress { get; set; }
    public string Source { get; set; } = "job";

    /// <summary>PLT-17: the delegator whose approval rights a delegate used in this request (audited as "on behalf of").</summary>
    public Guid? OnBehalfOfId { get; set; }

    public string? OnBehalfOfName { get; set; }

    /// <summary>PLT-20: the permission keys the API key is limited to (area.action); null for people.</summary>
    public IReadOnlyCollection<string>? CredentialScopes { get; set; }

    /// <summary>PLT-20: the API key the request authenticated with.</summary>
    public Guid? ApiKeyId { get; set; }

    /// <summary>PLT-22 AC8: the client operation id the request carried; a replay of the same id writes nothing new.</summary>
    public string? ClientOperationKey { get; set; }

    /// <summary>Run 8 MR8-06 (G3, DE4): the X-Client-Time header, when valid; audit rows carry it as client_time.</summary>
    public DateTimeOffset? ClientTime { get; set; }

    /// <summary>Run 8 MR8-06: the X-Client-Clock-Offset-Ms header (server minus device), when valid.</summary>
    public int? ClientClockOffsetMs { get; set; }

    /// <summary>Run 8 MR8-06: the X-Device-Id header (an install's claim, at most 100 printable characters), when valid.</summary>
    public string? ClientDeviceId { get; set; }

    /// <summary>Run 8 MR8-06/MOB-28: the X-App-Version header, when present (gated separately for mobile bearers).</summary>
    public string? ClientAppVersion { get; set; }

    /// <summary>Run 8 MR8-06: the X-Client-Platform header (ios, android or web), when valid.</summary>
    public string? ClientPlatform { get; set; }

    /// <summary>Run 8 R8-08: a malformed request-context header was IGNORED (noted in audit payloads, never a failure).</summary>
    public bool ClientContextInvalid { get; set; }

    public void SetServiceAccount(Guid orgId, Guid serviceAccountId, string name, Guid apiKeyId, IReadOnlyCollection<string> scopes)
    {
        OrgId = orgId;
        ActorId = serviceAccountId;
        ActorKind = ActorKind.ServiceAccount;
        ActorName = name;
        SessionId = null;
        ApiKeyId = apiKeyId;
        CredentialScopes = scopes;
        Source = "api";
    }

    public void SetUser(Guid orgId, Guid userId, string name, Guid? sessionId)
    {
        OrgId = orgId;
        ActorId = userId;
        ActorKind = ActorKind.User;
        ActorName = name;
        SessionId = sessionId;
        Source = "ui";
    }
}
