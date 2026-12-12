using Microsoft.AspNetCore.Http.Features;
using Microsoft.Net.Http.Headers;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Api.Infrastructure;

/// <summary>
/// The HTTP answer of every CSV export (Run 6 R3a, CO-R6-6, PLT-31): a chunked response (no Content-Length, response buffering off) written
/// by <see cref="CsvStreamWriter"/> while the rows are pulled. The plan (access, site filter, count, cap, audit committed) ran before this
/// result exists, so a refusal is an ordinary problem answer before the first byte. A server error mid-stream aborts the connection (never a
/// complete-looking short file) and logs the organization id and the error type only; a client that walks away just ends the stream.
/// </summary>
public sealed class CsvStreamResult(CsvStream file, string contentType = CsvStreamResult.Csv) : IResult
{
    public const string Csv = "text/csv; charset=utf-8";

    public async Task ExecuteAsync(HttpContext httpContext)
    {
        var res = httpContext.Response;
        res.ContentType = contentType;
        var disposition = new ContentDispositionHeaderValue("attachment");
        disposition.SetHttpFileName(await SandboxWatermark.FileNameAsync(httpContext, file.FileName));
        res.Headers.ContentDisposition = disposition.ToString();
        if (file.Notice is { } notice) res.Headers["X-Export-Notice"] = notice;
        httpContext.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
        var ct = httpContext.RequestAborted;
        try
        {
            await CsvStreamWriter.WriteAsync(res.Body, file.Header, file.Rows, ct, file.Preamble);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // the client walked away: the audit event was committed before the first byte; nothing more to write
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var log = httpContext.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger<CsvStreamResult>();
            var org = httpContext.User.FindFirst(Claims.OrgId)?.Value;
            log.LogError("CSV export stream failed for organization {OrgId}: {ErrorType}", org, ex.GetType().Name);
            if (!res.HasStarted) throw;
            httpContext.Abort();
        }
    }
}
