using Wrenchwell.Data;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Api.Infrastructure;

/// <summary>
/// Run 6 R4a (PLT-32 rule 5, A8): the export watermark of a sandbox organization. A file answered to a sandbox caller is named
/// SANDBOX-&lt;name&gt; and the response carries X-Ww-Environment: sandbox; the CSV cells are never altered (the import round trip
/// stays exact). A production organization gets neither. Every file answer of the API (CSV streams, packets, downloads) calls
/// <see cref="FileNameAsync"/> when it sets its Content-Disposition.
/// </summary>
public static class SandboxWatermark
{
    public static async Task<string> FileNameAsync(HttpContext http, string fileName)
    {
        var actor = http.RequestServices.GetRequiredService<ActorContext>();
        if (actor.OrgId is not { } org) return fileName;
        var db = http.RequestServices.GetRequiredService<AppDbContext>();
        if (await OrgEnvironment.KindAsync(db, org, http.RequestAborted) != Data.Entities.Run6ReportingValues.OrgKindSandbox) return fileName;
        http.Response.Headers[OrgEnvironment.Header] = Data.Entities.Run6ReportingValues.OrgKindSandbox;
        return fileName.StartsWith(OrgEnvironment.FilePrefix, StringComparison.Ordinal) ? fileName : OrgEnvironment.FilePrefix + fileName;
    }
}
