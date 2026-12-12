using Microsoft.Net.Http.Headers;

namespace Wrenchwell.Api.Infrastructure;

/// <summary>
/// Run 12 R2 (CO-R6-6, CO-R7-10 conformance): the HTTP answer of a rendered document export (the procedure revision PDF). It is not a CSV
/// export, so it carries no rows to stream; it writes the rendered document once, attachment-only, with nosniff and no-store, and names the
/// file through <see cref="SandboxWatermark.FileNameAsync"/> like every other file answer of the API (a sandbox caller gets SANDBOX-&lt;name&gt;).
/// The service has already written its audit event before this result exists, so a refusal is an ordinary problem answer before the first byte.
/// </summary>
public sealed class DocumentFileResult(byte[] document, string contentType, string fileName) : IResult
{
    public async Task ExecuteAsync(HttpContext httpContext)
    {
        var res = httpContext.Response;
        res.ContentType = contentType;
        res.ContentLength = document.Length;
        res.Headers.XContentTypeOptions = "nosniff";
        res.Headers.CacheControl = "private, no-store";
        var disposition = new ContentDispositionHeaderValue("attachment");
        disposition.SetHttpFileName(await SandboxWatermark.FileNameAsync(httpContext, fileName));
        res.Headers.ContentDisposition = disposition.ToString();
        await res.Body.WriteAsync(document, httpContext.RequestAborted);
    }
}
