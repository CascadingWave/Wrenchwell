using Wrenchwell.Api;
using Wrenchwell.Api.Endpoints;
using Wrenchwell.Api.Infrastructure;

var builder = WebApplication.CreateBuilder(args);
builder.Configuration.AddEnvironmentVariables("WW_");
var problems = builder.AddWrenchwellCore("wrenchwell-api");
problems.AddRange(ForwardedClientAddress.Problems(builder.Configuration)); // Run 18 R3 (F1997): addresses or CIDR networks, forward limit
if (problems.Count > 0)
{
    Console.Error.WriteLine("Wrenchwell API cannot start; missing or invalid settings: " + string.Join(", ", problems));
    return 2;
}

// Run 6 R4a PLT-29 (builder A4): the OpenAPI 3 document of /api/v1 (Microsoft.AspNetCore.OpenApi, MIT)
builder.Services.AddWrenchwellApiDocument();
// Run 8 R2 (MR8-15-AC2, D13): the quarantine replay dispatcher lives HERE because only the API layer reaches every owning module
builder.Services.AddScoped<Wrenchwell.Modules.Mobile.Contracts.IQuarantineReplayer, QuarantineReplayDispatcher>();
builder.Services.AddScoped<Wrenchwell.Modules.Mobile.MobileQuarantineService>(); // Run 8 R2 MR8-15: API host only (needs the replayer above)
var app = builder.Build();
// R6c PLT-19: behind the packaged reverse proxy the client address comes from X-Forwarded-For, trusted only from the
// proxy addresses configured in Web:TrustedProxies (comma separated); without the setting no forwarded header is trusted
// Run 18 R3 (F1997): the entries may be CIDR networks and Web:ForwardLimit reads more than one hop (cloud load balancer, then the web proxy)
if (ForwardedClientAddress.Options(app.Configuration) is { } fwd)
{
    app.UseForwardedHeaders(fwd);
}

// Run 17 Gate 4 (H1, Podium2_Role_QA_Engineer "Security headers and status codes"): an API answer is never stored by a browser or a shared
// cache - Cache-Control: no-store on every /api answer that sets none of its own (file downloads keep their "private, no-store"); first in the
// pipeline so refusals (401, 403, 429, problems) carry it too
app.Use((ctx, nextMw) =>
{
    if (ctx.Request.Path.StartsWithSegments("/api"))
    {
        ctx.Response.OnStarting(() =>
        {
            if (string.IsNullOrEmpty(ctx.Response.Headers.CacheControl)) ctx.Response.Headers.CacheControl = "no-store";
            // H1b: never content-sniffed, even where no edge adds the header (the packaged Caddy edge adds it too)
            if (string.IsNullOrEmpty(ctx.Response.Headers.XContentTypeOptions)) ctx.Response.Headers.XContentTypeOptions = "nosniff";
            return Task.CompletedTask;
        });
    }

    return nextMw(ctx);
});

app.UseMiddleware<RequestLogMiddleware>(); // R6d: route template only, never the raw path (one-time tokens travel in paths)
app.UseMiddleware<ApiVersionMiddleware>(); // Run 6 R4a PLT-29: X-Api-Version on /api/v1; /api/v2 (reserved) and other versions answer 404 version_not_available
app.UseMiddleware<ProblemMiddleware>();
app.UseAuthentication();
app.UseMiddleware<ApiKeyMiddleware>(); // R6c PLT-20 API keys (header only)
app.UseMiddleware<MobileBearerMiddleware>(); // Run 8 MR8-05 (D2): opaque mobile bearer beside the cookie and the key
app.UseMiddleware<RequestLimitPartitionMiddleware>(); // R6d PLT-49 AC1: who the request counts against
app.UseRateLimiter(); // R6d PLT-49 AC1: 429 with Retry-After per organization and per client
app.UseMiddleware<CsrfMiddleware>();
app.UseMiddleware<RequestContextMiddleware>(); // Run 8 MR8-06: device and time headers into the audit context (never fails a request)
app.UseMiddleware<TenantScopeMiddleware>();
app.UseMiddleware<VersionGateMiddleware>(); // Run 8 MOB-28 (D19): 426 before any processing; runs inside the tenant scope, before idempotency
app.UseMiddleware<DeleteGuardMiddleware>(); // R6d PLT-23 AC1: a DELETE to a record is refused by record and audited as a denied delete
app.UseMiddleware<ClientOperationMiddleware>(); // R6d PLT-22 AC8: X-Client-Operation-Id, one record and one audit row per operation

app.MapGet("/healthz", Health.CheckAsync).Public();
var api = app.MapGroup("/api/v1").WithCredentialLimits(); // C-14: per-address policy on the credential routes (RequestLimits.IsCredentialRoute)
api.MapIdentity();
api.MapRecords();
api.MapConfig();
api.MapOperator();
api.MapNotifications();
api.MapLocations(); // R4 locations, classes, criticality
api.MapAssets();
api.MapCustody(); // Run 2 AST-30 / INV-29
api.MapWorkOrders(); // Run 3 R1a work order core
api.MapChecklists(); // Run 3 R4a checklist templates, steps on orders, follow-up, inspection records, work order templates
api.MapClocks(); // Run 4 R1a clock templates (PEN-01, PMS-21)
api.MapSchedulingSites(); // Run 4 R1b site time zone and calendar exclusions (PLN-09, PLN-08)
api.MapWorkOrderClocks(); // Run 4 R1b deadline clocks on orders (PMS-21)
api.MapPm(); // Run 4 R2 PM schedules (PMS-01, 02, 03, 07, 09, 13, 14, 15)
api.MapInspections(); // Run 4 R5 inspection tracker, pre-use checks, route stop skip (WOM-50, PMS-22, PMS-23, PMS-24)
api.MapPlanning(); // Run 4 R6a schedule command, board, availability, frozen week (PLN-01, PLN-02, PLN-03, PLN-04)
api.MapAutomation(); // Run 4 R7 automation rules, engine run log, kill switch (PLT-55..PLT-61)
api.MapProjects(); // Run 4 R8 projects, membership, read-time roll-up and progress (WOM-61, WOM-62, WOM-63)
api.MapInventoryCatalogue(); // Run 5 R2 catalogue context and transfers (INV-02, 03, 04, 13)
api.MapPurchasing(); // Run 5 R3 purchasing (INV-18..24)
api.MapInventory(); // Run 5 R1 parts, units, storerooms and bins, stock ledger, negative stock, labels and scan (INV-01..12)
api.MapInventoryR4(); // Run 5 R4 counts, calibration, measuring instrument flag, consistency check (INV-28, INV-30, K235)
api.MapInventoryImportExport(); // Run 5 R4 inventory and purchasing exports, Reorder off (INV-33, K234, K238)
api.MapReporting(); // Run 6 R1 reporting foundation: access decision, KPI library and settings, targets, trend, live values, recompute (RPT-05..08, 13, 14)
api.MapCalculations(); // Run 9 R1 calculation registry, parameter sets, runs, replay, recompute queue (PEN-06 to PEN-09)
api.MapReviews(); // Run 9 R1b review task templates and review tasks with a due clock (PEN-10)
api.MapPackRecords(); // Run 9 R2 pack records, signature levels per record type, retention floor acknowledgments, pending anchors (PEN-13 to PEN-16)
api.MapSafetyR1c(); // Run 12 R1c pack record links and entries (S5b, S5c), role templates and their instances (S22)
api.MapSafetyR1d(); // Run 12 R1d procedures, revision print and export, the no-procedure list, retraining tasks, training records, authorized-employee warnings
api.MapSafetyR3(); // Run 12 R3 eligible inspectors, deviations (record, follow-up, resolve) and the inspection certificate (SAF-27, SAF-31, SAF-32)
api.MapSafetyR5(); // Run 12 R5 per-job lockout records (devices, steps, notices, group, responsible, handover, lists) and procedure exchanges (SAF-37 to SAF-44)
api.MapSafetyR6(); // Run 12 R6 part A: SDS access (details, use areas, safety panel, area list and print) and the holder retention floor acknowledgment (SAF-64, SAF-68)
api.MapAttributes(); // Run 9 R2 effective-dated asset attributes (PEN-17)
api.MapSigningR3(); // Run 9 R3 record signatures by slot, verify, step-up settings, procedure authorizations, certifications, identity attestations, sign-only accounts (PEN-19 to PEN-28)
api.MapIdentityR6(); // Run 14 R6 suspend, reinstate, status history and certification as at (REF-59, REF-60)
api.MapPeopleAccessR4(); // Run 9 R4 qualification end and by-scope, qualification requirements, visibility rules, external read accounts, location and storeroom fields and flags (PEN-29 to PEN-33, PEN-39, PEN-40)
api.MapSignaturesAndSafety(); // Run 3 R4b signatures, safety panel and acknowledgement, permits, My work
api.MapCloseout(); // Run 3 R6a closeout: complete, verify, close, return, out of service, cost, failure codes
api.MapAfterSeal(); // Run 3 R6b after the seal: addenda, correction requests, reopen, follow-ups, retention banner, labour rates
api.MapExecution(); // Run 3 R5a time entries and corrections, downtime, parts placeholder, other costs, files and photos, asset outcomes and lines, asset history
api.MapRequests(); // Run 3 R2a requests core and intake link administration
api.MapComments(); // Run 3 R5b comments and mentions on requests and work orders (no DELETE route)
api.MapPublicIntake(); // Run 3 R2a public intake (anonymous; policy public-intake)
api.MapMeters(); // R5 meters and readings
api.MapAssetRecords(); // R5c documents, warranties, parts list, cost, class fields
api.MapPermitsDocumentsHoldsR5(); // Run 9 R5 permit template versions, permits, slots, links and status, document approval, links and pins, controlled register, holds, idle assets (PEN-34 to PEN-38)
api.MapFleet(); // Run 13 R1 Fleet routes (FLT-12)
api.MapRefrigerant(); // Run 14 R1 Pack C refrigerant routes (REF-01 to REF-10)
api.MapHealthcare(); // Run 13b R2 Pack B2 Healthcare impairment routes (HCF-19 to HCF-29)
api.MapFood(); // Run 15 R5 Pack D Food broken-part routes (FDA-11)
api.MapPackSigningR5(); // Run 14 R5 generic signing reads (eligible signers, REF-57)
api.MapR6(); // Run 9 R6 couplings, derived validity, limit sets, readings by instrument, part checks, timed entries (PEN-41 to PEN-47)
api.MapPackDR1(); // Run 15 R1 Pack D signature foundation: regulated records settings, bulk signature verify (REC-01, REC-12)
api.MapPackDR2(); // Run 15 R2 Pack D: credential requests (REC-20) and the regulated records settings writes (REC-30, F1605)
api.MapPackDR3Copy(); // Run 15 R3 Pack D: the verify-copy action of a stored packet (REC-37)
api.MapPackDR3(); // Run 15 R3 Pack D: signing locks (REC-33), authenticator checks (REC-34), access review (REC-35)
api.MapPackDR4(); // Run 15 R4 Pack D: the written policy acknowledgment and its pending list (REC-48)
api.MapR7(); // Run 9 R7 packet required items, protected export download, releases and install checks, clock health, switch-off preview, hold status (PEN-48 to PEN-53)
api.MapImports(); // R5a CSV import
api.MapLabels(); // R5b labels, scan resolve, operator badges
api.MapIdentityAccess(); // R6c service accounts, teams, qualifications, delegation, allow-lists, password reset
api.MapUsability(); // UX1 preferences, recent items, quick find
api.MapApiSurface(); // Run 6 R4a PLT-29 / RPT-24 (builder A4): GET /openapi.json, report rows and CSV for keys, KPI list, values and definition
api.MapPlatformR4(); // Run 6 R4a PLT-30 / PLT-54 (builder C4): webhook subscriptions, the signed pull feed /events, onboarding (sandboxes: OperatorEndpoints)
api.MapMobile(); // Run 8 R1a MR8-05/MOB-28/MOB-23: mobile token sign-in, version policy, config, own-device routes
api.MapDevices(); // Run 8 R1a PLT-62 (D14): device registry and revoke for Administrators
api.MapMobileSync(); // Run 8 R2 MR8-12..15/MOB-09-R8: sync reads, runs, reconcile, quarantine intake, conflicts, offline marks
api.MapDeviceQuarantine(); // Run 8 R2 MR8-15: admin review of held envelopes (devices area)
api.MapPush(); // Run 8 R4a MR8-20/PLT-27-R8: own-device push registrations, push provider settings with a second approver

// Run 6 R4a PLT-29: --openapi-out <file> writes docs/api/openapi.v1.json, --openapi-check <file> fails when it differs (build step)
if (await ApiDocument.RunCliAsync(app, args) is { } documentExit) return documentExit;

Wrenchwell.Hosting.RuntimeCheck.LogAtStartup(app.Logger); // Run 7 fix round 3 FR-R7-5: warn only, never blocks start
app.Run();
return 0;

public partial class Program;
