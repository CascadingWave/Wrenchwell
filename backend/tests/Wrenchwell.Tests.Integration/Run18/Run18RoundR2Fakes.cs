using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Web;
using System.Xml.Linq;
using Amazon.Runtime;
using Amazon.S3;
using Azure.Core.Pipeline;
using Azure.Storage;
using Azure.Storage.Blobs;
using Wrenchwell.Modules.Files;

namespace Wrenchwell.Tests.Integration.Run18;

/// <summary>One request as the fake endpoint received it (no body; header values joined with ", ").</summary>
public sealed record FakeRequest(string Method, string PathAndQuery, string Bucket, string Key, IReadOnlyDictionary<string, string> Headers)
{
    public string? Header(string name) => Headers.TryGetValue(name, out var v) ? v : null;
}

/// <summary>
/// Run 18 R2 (F1964) test double: an IN-PROCESS object storage endpoint (HttpMessageHandler) that the real SDK clients talk to; no socket,
/// no DNS, no cloud. Objects live in a ConcurrentDictionary keyed by (container or bucket, key); every request is recorded. The two
/// subclasses emulate just enough of the Azure Blob and S3 REST semantics (create-only put, get, head, delete, list with paging).
/// All credentials used with it are literally FAKE.
/// </summary>
public abstract class FakeObjectEndpoint : HttpMessageHandler
{
    public sealed record StoredObject(byte[] Data, string ETag, DateTimeOffset LastModified);

    private readonly ConcurrentQueue<FakeRequest> _requests = new();

    public ConcurrentDictionary<(string Bucket, string Key), StoredObject> Objects { get; } = new();

    /// <summary>The listing page size (the real services answer at most 1000 or 5000; a test sets 2 to force paging).</summary>
    public int PageSize { get; set; } = 1000;

    public IReadOnlyList<FakeRequest> Requests => [.. _requests];

    public abstract string Provider { get; }

    public abstract string FilesBucket { get; }

    public abstract string BackupBucket { get; }

    public void ClearRequests() => _requests.Clear();

    public byte[]? Read(string bucket, string key) => Objects.TryGetValue((bucket, key), out var o) ? o.Data : null;

    /// <summary>Replaces (or plants) an object bypassing every condition: the "tamper in the store" step of a test.</summary>
    public void Plant(string bucket, string key, byte[] data) => Objects[(bucket, key)] = Create(data);

    /// <summary>A new stored object as this service would record it (S3: the ETag of a single-part object is the MD5 hex, which the SDK checks).</summary>
    protected virtual StoredObject Create(byte[] data) => NewObject(data);

    public IReadOnlyList<string> Keys(string bucket) => [.. Objects.Keys.Where(k => k.Bucket == bucket).Select(k => k.Key).Order(StringComparer.Ordinal)];

    /// <summary>Requests that wrote an object (PUT to a key; a container or bucket create is not counted).</summary>
    public IReadOnlyList<FakeRequest> ObjectPuts => [.. Requests.Where(r => r.Method == "PUT" && r.Key.Length > 0)];

    protected static StoredObject NewObject(byte[] data) =>
        new(data, "\"0x" + Convert.ToHexString(RandomNumberGenerator.GetBytes(8)) + "\"", DateTimeOffset.UtcNow);

    protected abstract Task<HttpResponseMessage> HandleAsync(HttpRequestMessage request, string bucket, string key, byte[] body, CancellationToken ct);

    protected abstract (string Bucket, string Key) Route(Uri uri);

    protected sealed override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var (bucket, key) = Route(request.RequestUri!);
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var h in request.Headers) headers[h.Key] = string.Join(", ", h.Value);
        if (request.Content is not null)
        {
            foreach (var h in request.Content.Headers) headers[h.Key] = string.Join(", ", h.Value);
        }

        _requests.Enqueue(new FakeRequest(request.Method.Method, request.RequestUri!.PathAndQuery, bucket, key, headers));
        var body = request.Content is null ? [] : await request.Content.ReadAsByteArrayAsync(cancellationToken);
        var response = await HandleAsync(request, bucket, key, body, cancellationToken);
        response.RequestMessage = request;
        return response;
    }

    protected static string Rfc1123(DateTimeOffset t) => t.UtcDateTime.ToString("r", CultureInfo.InvariantCulture);

    protected static HttpResponseMessage Bytes(HttpStatusCode status, byte[] data, string contentType, bool head = false)
    {
        var res = new HttpResponseMessage(status) { Content = new ByteArrayContent(head ? [] : data) };
        res.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(contentType);
        res.Content.Headers.ContentLength = data.Length;
        return res;
    }

    protected static (long From, long To)? Range(HttpRequestMessage request, string? alt, long size)
    {
        var raw = alt ?? (request.Headers.TryGetValues("Range", out var r) ? r.FirstOrDefault() : null);
        if (string.IsNullOrEmpty(raw) || !raw.StartsWith("bytes=", StringComparison.Ordinal)) return null;
        var parts = raw["bytes=".Length..].Split('-');
        var from = long.Parse(parts[0], CultureInfo.InvariantCulture);
        var to = parts.Length > 1 && parts[1].Length > 0 ? Math.Min(long.Parse(parts[1], CultureInfo.InvariantCulture), size - 1) : size - 1;
        return (from, to);
    }
}

/// <summary>
/// FAKE Azure Blob endpoint (path style http://127.0.0.1:10000/fakeaccount/{container}/{blob}). Emulates: PUT blob (x-ms-blob-type
/// BlockBlob required; If-None-Match: * gives 409 BlobAlreadyExists when present), GET (x-ms-range / Range honoured, 404 BlobNotFound),
/// HEAD (404 without a body), DELETE (202 / 404 BlobNotFound), List Blobs XML (restype=container&amp;comp=list, prefix, marker,
/// maxresults; PageSize caps a page), PUT container (201 / 409 ContainerAlreadyExists). Error code in x-ms-error-code and the XML body.
/// </summary>
public sealed class FakeAzureBlobEndpoint : FakeObjectEndpoint
{
    public const string Account = "fakeaccount";
    public static readonly Uri ServiceUri = new("http://127.0.0.1:10000/" + Account);
    /// <summary>The FAKE account key (base64 of a FAKE marker), never a real key.</summary>
    public static readonly string AccountKey = Convert.ToBase64String("FAKE-KEY-FOR-TESTS-ONLY"u8.ToArray());

    public ConcurrentDictionary<string, bool> Containers { get; } = new(StringComparer.Ordinal);

    public FakeAzureBlobEndpoint(string files = "files", string backups = "backups")
    {
        FilesBucket = files;
        BackupBucket = backups;
        Containers[files] = true;
        Containers[backups] = true;
    }

    public override string Provider => StorageProviders.AzureBlob;

    public override string FilesBucket { get; }

    public override string BackupBucket { get; }

    /// <summary>A real BlobContainerClient (shared key, FAKE) whose transport is this handler; no retry.</summary>
    public BlobContainerClient Container(string name) =>
        new(new Uri(ServiceUri + "/" + name), new StorageSharedKeyCredential(Account, AccountKey),
            new BlobClientOptions { Transport = new HttpClientTransport(new HttpClient(this, disposeHandler: false)), Retry = { MaxRetries = 0 } });

    public AzureBlobFileStore Store(bool withBackups = true) => new(Container(FilesBucket), withBackups ? Container(BackupBucket) : null);

    protected override (string Bucket, string Key) Route(Uri uri)
    {
        // /fakeaccount/{container}/{blob...}
        var path = uri.AbsolutePath.TrimStart('/');
        var parts = path.Split('/', 3);
        var container = parts.Length > 1 ? parts[1] : string.Empty;
        var blob = parts.Length > 2 ? Uri.UnescapeDataString(parts[2]) : string.Empty;
        return (container, blob);
    }

    private static HttpResponseMessage WithStd(HttpResponseMessage res)
    {
        res.Headers.TryAddWithoutValidation("x-ms-request-id", Guid.NewGuid().ToString());
        res.Headers.TryAddWithoutValidation("x-ms-version", "2025-01-05");
        res.Headers.TryAddWithoutValidation("Date", Rfc1123(DateTimeOffset.UtcNow));
        return res;
    }

    private static HttpResponseMessage Error(HttpStatusCode status, string code, bool head)
    {
        var xml = $"<?xml version=\"1.0\" encoding=\"utf-8\"?><Error><Code>{code}</Code><Message>{code} (fake endpoint)</Message></Error>";
        var res = head ? new HttpResponseMessage(status) { Content = new ByteArrayContent([]) } : Bytes(status, Encoding.UTF8.GetBytes(xml), "application/xml");
        res.Headers.TryAddWithoutValidation("x-ms-error-code", code);
        return WithStd(res);
    }

    private static HttpResponseMessage Empty(HttpStatusCode status) => WithStd(new HttpResponseMessage(status) { Content = new ByteArrayContent([]) });

    private static void Props(HttpResponseMessage res, StoredObject o)
    {
        res.Headers.ETag = System.Net.Http.Headers.EntityTagHeaderValue.Parse(o.ETag);
        res.Content.Headers.LastModified = o.LastModified;
        res.Headers.TryAddWithoutValidation("x-ms-blob-type", "BlockBlob");
        res.Headers.TryAddWithoutValidation("x-ms-creation-time", Rfc1123(o.LastModified));
        res.Headers.TryAddWithoutValidation("x-ms-server-encrypted", "true");
        res.Headers.TryAddWithoutValidation("x-ms-lease-state", "available");
        res.Headers.TryAddWithoutValidation("x-ms-lease-status", "unlocked");
        res.Headers.AcceptRanges.Add("bytes");
    }

    protected override Task<HttpResponseMessage> HandleAsync(HttpRequestMessage request, string bucket, string key, byte[] body, CancellationToken ct)
    {
        var q = HttpUtility.ParseQueryString(request.RequestUri!.Query);
        var method = request.Method.Method;
        var head = method == "HEAD";
        string? H(string name) => request.Headers.TryGetValues(name, out var v) ? v.FirstOrDefault() : null;

        if (q["restype"] == "container" && key.Length == 0)
        {
            if (method == "PUT")
            {
                return Task.FromResult(Containers.TryAdd(bucket, true) ? Empty(HttpStatusCode.Created) : Error(HttpStatusCode.Conflict, "ContainerAlreadyExists", false));
            }

            if (method == "GET" && q["comp"] == "list") return Task.FromResult(List(bucket, q["prefix"] ?? string.Empty, q["marker"], q["maxresults"]));
            if (method is "GET" or "HEAD")
            {
                return Task.FromResult(Containers.ContainsKey(bucket) ? Empty(HttpStatusCode.OK) : Error(HttpStatusCode.NotFound, "ContainerNotFound", head));
            }
        }

        if (!Containers.ContainsKey(bucket)) return Task.FromResult(Error(HttpStatusCode.NotFound, "ContainerNotFound", head));
        if (key.Length == 0 || q["comp"] is { Length: > 0 }) return Task.FromResult(Error(HttpStatusCode.BadRequest, "UnsupportedByFake", head));

        switch (method)
        {
            case "PUT":
            {
                if (!string.Equals(H("x-ms-blob-type"), "BlockBlob", StringComparison.Ordinal)) return Task.FromResult(Error(HttpStatusCode.BadRequest, "MissingRequiredHeader", false));
                var created = NewObject(body);
                if (H("If-None-Match") == "*")
                {
                    if (!Objects.TryAdd((bucket, key), created)) return Task.FromResult(Error(HttpStatusCode.Conflict, "BlobAlreadyExists", false));
                }
                else
                {
                    Objects[(bucket, key)] = created;
                }

                var res = Empty(HttpStatusCode.Created);
                res.Headers.ETag = System.Net.Http.Headers.EntityTagHeaderValue.Parse(created.ETag);
                res.Content.Headers.LastModified = created.LastModified;
                res.Content.Headers.ContentMD5 = MD5.HashData(body);
                res.Headers.TryAddWithoutValidation("x-ms-request-server-encrypted", "true");
                if (H("x-ms-content-crc64") is { } crc) res.Headers.TryAddWithoutValidation("x-ms-content-crc64", crc);
                return Task.FromResult(res);
            }

            case "GET":
            case "HEAD":
            {
                if (!Objects.TryGetValue((bucket, key), out var o)) return Task.FromResult(Error(HttpStatusCode.NotFound, "BlobNotFound", head));
                var range = head ? null : Range(request, H("x-ms-range"), o.Data.Length);
                HttpResponseMessage res;
                if (range is { } r)
                {
                    if (o.Data.Length == 0 || r.From >= o.Data.Length) return Task.FromResult(Error(HttpStatusCode.RequestedRangeNotSatisfiable, "InvalidRange", false));
                    var slice = o.Data[(int)r.From..((int)r.To + 1)];
                    res = WithStd(Bytes(HttpStatusCode.PartialContent, slice, "application/octet-stream"));
                    res.Content.Headers.ContentRange = new System.Net.Http.Headers.ContentRangeHeaderValue(r.From, r.To, o.Data.Length);
                }
                else
                {
                    res = WithStd(Bytes(HttpStatusCode.OK, o.Data, "application/octet-stream", head));
                }

                Props(res, o);
                return Task.FromResult(res);
            }

            case "DELETE":
                return Task.FromResult(Objects.TryRemove((bucket, key), out _) ? Empty(HttpStatusCode.Accepted) : Error(HttpStatusCode.NotFound, "BlobNotFound", false));
            default:
                return Task.FromResult(Error(HttpStatusCode.MethodNotAllowed, "UnsupportedByFake", head));
        }
    }

    private HttpResponseMessage List(string container, string prefix, string? marker, string? maxResults)
    {
        if (!Containers.ContainsKey(container)) return Error(HttpStatusCode.NotFound, "ContainerNotFound", false);
        var size = Math.Min(PageSize, maxResults is { Length: > 0 } m ? int.Parse(m, CultureInfo.InvariantCulture) : 5000);
        var all = Keys(container).Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).ToList();
        var start = string.IsNullOrEmpty(marker) ? 0 : all.FindIndex(k => string.CompareOrdinal(k, marker) >= 0);
        if (start < 0) start = all.Count;
        var page = all.Skip(start).Take(size).ToList();
        var next = start + page.Count < all.Count ? all[start + page.Count] : string.Empty;
        var blobs = new XElement("Blobs", page.Select(k =>
        {
            var o = Objects[(container, k)];
            return new XElement("Blob", new XElement("Name", k), new XElement("Properties",
                new XElement("Creation-Time", Rfc1123(o.LastModified)), new XElement("Last-Modified", Rfc1123(o.LastModified)),
                new XElement("Etag", o.ETag), new XElement("Content-Length", o.Data.Length), new XElement("Content-Type", "application/octet-stream"),
                new XElement("BlobType", "BlockBlob"), new XElement("LeaseStatus", "unlocked"), new XElement("LeaseState", "available"),
                new XElement("ServerEncrypted", "true")));
        }));
        var doc = new XElement("EnumerationResults", new XAttribute("ServiceEndpoint", ServiceUri + "/"), new XAttribute("ContainerName", container),
            new XElement("Prefix", prefix), new XElement("Marker", marker ?? string.Empty), new XElement("MaxResults", size), blobs, new XElement("NextMarker", next));
        return WithStd(Bytes(HttpStatusCode.OK, Encoding.UTF8.GetBytes("<?xml version=\"1.0\" encoding=\"utf-8\"?>" + doc.ToString(SaveOptions.DisableFormatting)), "application/xml"));
    }
}

/// <summary>
/// FAKE S3 endpoint (path style http://fake-s3.invalid/{bucket}/{key}; the host is never resolved, the handler answers in process).
/// Emulates: PutObject (aws-chunked bodies decoded; If-None-Match: * gives 412 PreconditionFailed when present), GetObject (404 NoSuchKey),
/// HeadObject (404 without a body), DeleteObject (204 whether or not the key existed, like S3), ListObjectsV2 XML (prefix,
/// continuation-token, max-keys; PageSize caps a page).
/// </summary>
public sealed class FakeS3Endpoint(string files = "fake-files", string backups = "fake-backups") : FakeObjectEndpoint
{
    public const string AccessKeyId = "FAKEKEYID";
    public const string SecretAccessKey = "FAKESECRET";
    public static readonly Uri ServiceUrl = new("http://fake-s3.invalid");

    static FakeS3Endpoint()
    {
        // never reach for an instance metadata service from a test process (credentials or region)
        Environment.SetEnvironmentVariable("AWS_EC2_METADATA_DISABLED", "true");
    }

    public override string Provider => StorageProviders.S3;

    public override string FilesBucket { get; } = files;

    public override string BackupBucket { get; } = backups;

    private sealed class Factory(HttpMessageHandler handler) : HttpClientFactory
    {
        public override HttpClient CreateHttpClient(IClientConfig clientConfig) => new(handler, disposeHandler: false);

        public override bool UseSDKHttpClientCaching(IClientConfig clientConfig) => false;

        public override bool DisposeHttpClientsAfterUse(IClientConfig clientConfig) => true;
    }

    /// <summary>A real AmazonS3Client (FAKE static credentials, path style, no retry) whose HTTP goes to this handler.</summary>
    public AmazonS3Client Client() => new(new BasicAWSCredentials(AccessKeyId, SecretAccessKey), new AmazonS3Config
    {
        ServiceURL = ServiceUrl.ToString(),
        ForcePathStyle = true,
        AuthenticationRegion = "us-east-1",
        MaxErrorRetry = 0,
        HttpClientFactory = new Factory(this),
    });

    public S3FileStore Store(bool withBackups = true) => new(Client(), FilesBucket, withBackups ? BackupBucket : null);

    protected override (string Bucket, string Key) Route(Uri uri)
    {
        var path = uri.AbsolutePath.TrimStart('/');
        var slash = path.IndexOf('/', StringComparison.Ordinal);
        return slash < 0 ? (Uri.UnescapeDataString(path), string.Empty) : (Uri.UnescapeDataString(path[..slash]), Uri.UnescapeDataString(path[(slash + 1)..]));
    }

    protected override StoredObject Create(byte[] data) => NewObject(data) with { ETag = "\"" + Convert.ToHexStringLower(MD5.HashData(data)) + "\"" };

    private static HttpResponseMessage WithStd(HttpResponseMessage res)
    {
        res.Headers.TryAddWithoutValidation("x-amz-request-id", Convert.ToHexString(RandomNumberGenerator.GetBytes(8)));
        res.Headers.TryAddWithoutValidation("x-amz-id-2", "fake");
        res.Headers.TryAddWithoutValidation("Server", "AmazonS3");
        return res;
    }

    private static HttpResponseMessage Error(HttpStatusCode status, string code, bool head, string? key = null)
    {
        var xml = $"<?xml version=\"1.0\" encoding=\"UTF-8\"?><Error><Code>{code}</Code><Message>{code} (fake endpoint)</Message>"
            + (key is null ? string.Empty : $"<Key>{System.Security.SecurityElement.Escape(key)}</Key>") + "<RequestId>FAKE</RequestId><HostId>FAKE</HostId></Error>";
        var res = head ? new HttpResponseMessage(status) { Content = new ByteArrayContent([]) } : Bytes(status, Encoding.UTF8.GetBytes(xml), "application/xml");
        return WithStd(res);
    }

    private static HttpResponseMessage Empty(HttpStatusCode status) => WithStd(new HttpResponseMessage(status) { Content = new ByteArrayContent([]) });

    /// <summary>Decodes an aws-chunked body ("{hex size}[;chunk-signature=..]\r\n{data}\r\n ... 0..\r\n{trailers}\r\n").</summary>
    public static byte[] DecodeAwsChunked(byte[] body)
    {
        using var output = new MemoryStream();
        var i = 0;
        while (i < body.Length)
        {
            var eol = IndexOfCrlf(body, i);
            if (eol < 0) break;
            var line = Encoding.ASCII.GetString(body, i, eol - i);
            var size = int.Parse(line.Split(';')[0].Trim(), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            i = eol + 2;
            if (size == 0) break;
            output.Write(body, i, size);
            i += size + 2;
        }

        return output.ToArray();
    }

    private static int IndexOfCrlf(byte[] b, int from)
    {
        for (var i = from; i + 1 < b.Length; i++)
        {
            if (b[i] == '\r' && b[i + 1] == '\n') return i;
        }

        return -1;
    }

    private static bool IsChunked(HttpRequestMessage request, string? sha)
    {
        var encoding = request.Content?.Headers.ContentEncoding ?? [];
        return (sha?.StartsWith("STREAMING-", StringComparison.Ordinal) ?? false) || encoding.Any(e => e.Contains("aws-chunked", StringComparison.OrdinalIgnoreCase));
    }

    protected override Task<HttpResponseMessage> HandleAsync(HttpRequestMessage request, string bucket, string key, byte[] body, CancellationToken ct)
    {
        var q = HttpUtility.ParseQueryString(request.RequestUri!.Query);
        var method = request.Method.Method;
        var head = method == "HEAD";
        string? H(string name) => request.Headers.TryGetValues(name, out var v) ? v.FirstOrDefault() : null;

        if (key.Length == 0)
        {
            if (method == "GET" && q["list-type"] == "2") return Task.FromResult(List(bucket, q["prefix"] ?? string.Empty, q["continuation-token"], q["max-keys"]));
            return Task.FromResult(Error(HttpStatusCode.BadRequest, "UnsupportedByFake", head));
        }

        // Run 18 Gate 4 orchestrator review round 2 (item C), DISCLOSED FIXTURE CHANGE by QA: multipart upload emulated (it answered 501
        // UnsupportedByFake before), so S3FileStore.PutBackupAsync's multipart path can be tested against the real SDK client
        if (Multipart(request, method, bucket, key, body, q) is { } mp) return Task.FromResult(mp);

        switch (method)
        {
            case "PUT":
            {
                if (H("x-amz-copy-source") is not null || q.Count > 0 && (q["uploadId"] is not null || q["partNumber"] is not null))
                {
                    return Task.FromResult(Error(HttpStatusCode.NotImplemented, "UnsupportedByFake", false));
                }

                var data = IsChunked(request, H("x-amz-content-sha256")) ? DecodeAwsChunked(body) : body;
                var created = Create(data);
                if (H("If-None-Match") == "*")
                {
                    if (!Objects.TryAdd((bucket, key), created)) return Task.FromResult(Error(HttpStatusCode.PreconditionFailed, "PreconditionFailed", false, key));
                }
                else
                {
                    Objects[(bucket, key)] = created;
                }

                var res = Empty(HttpStatusCode.OK);
                res.Headers.ETag = System.Net.Http.Headers.EntityTagHeaderValue.Parse(created.ETag);
                return Task.FromResult(res);
            }

            case "GET":
            case "HEAD":
            {
                if (!Objects.TryGetValue((bucket, key), out var o)) return Task.FromResult(Error(HttpStatusCode.NotFound, "NoSuchKey", head, key));
                var range = head ? null : Range(request, null, o.Data.Length);
                HttpResponseMessage res;
                if (range is { } r && o.Data.Length > 0)
                {
                    var slice = o.Data[(int)r.From..((int)r.To + 1)];
                    res = WithStd(Bytes(HttpStatusCode.PartialContent, slice, "application/octet-stream"));
                    res.Content.Headers.ContentRange = new System.Net.Http.Headers.ContentRangeHeaderValue(r.From, r.To, o.Data.Length);
                }
                else
                {
                    res = WithStd(Bytes(HttpStatusCode.OK, o.Data, "application/octet-stream", head));
                }

                res.Headers.ETag = System.Net.Http.Headers.EntityTagHeaderValue.Parse(o.ETag);
                res.Content.Headers.LastModified = o.LastModified;
                res.Headers.AcceptRanges.Add("bytes");
                return Task.FromResult(res);
            }

            case "DELETE":
                Objects.TryRemove((bucket, key), out _);
                return Task.FromResult(Empty(HttpStatusCode.NoContent)); // S3 answers 204 whether or not the key existed
            default:
                return Task.FromResult(Error(HttpStatusCode.MethodNotAllowed, "UnsupportedByFake", head));
        }
    }

    // ------------------------------------------------------------------------------------------- multipart upload (DISCLOSED fixture change, item C)

    private sealed record Upload(string Bucket, string Key, ConcurrentDictionary<int, (byte[] Data, string ETag)> Parts);

    private readonly ConcurrentDictionary<string, Upload> _uploads = new(StringComparer.Ordinal);
    private readonly ConcurrentQueue<string> _multipartStarts = new();
    private readonly ConcurrentQueue<(string Key, int PartNumber, int Size)> _multipartParts = new();
    private readonly ConcurrentQueue<string> _multipartAborts = new();
    private readonly ConcurrentQueue<string> _multipartCompletes = new();

    /// <summary>Keys a multipart upload was started for (CreateMultipartUpload), in order.</summary>
    public IReadOnlyList<string> MultipartStarts => [.. _multipartStarts];

    /// <summary>Parts received (UploadPart): key, part number, decoded size.</summary>
    public IReadOnlyList<(string Key, int PartNumber, int Size)> MultipartParts => [.. _multipartParts];

    /// <summary>Keys an AbortMultipartUpload was received for.</summary>
    public IReadOnlyList<string> MultipartAborts => [.. _multipartAborts];

    /// <summary>Keys whose CompleteMultipartUpload stored the object.</summary>
    public IReadOnlyList<string> MultipartCompletes => [.. _multipartCompletes];

    /// <summary>Uploads started and neither completed nor aborted.</summary>
    public int OpenUploads => _uploads.Count;

    private static bool HasFlag(Uri uri, string flag) =>
        uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries).Any(p => p == flag || p.StartsWith(flag + "=", StringComparison.Ordinal));

    /// <summary>
    /// POST ?uploads (InitiateMultipartUploadResult with an UploadId), PUT ?partNumber=&amp;uploadId= (ETag header), POST ?uploadId= with a
    /// CompleteMultipartUpload body (CompleteMultipartUploadResult; If-None-Match: * gives 412 PreconditionFailed when the key exists, and the
    /// upload stays open like S3), DELETE ?uploadId= (204). Null when the request is not a multipart call.
    /// </summary>
    private HttpResponseMessage? Multipart(HttpRequestMessage request, string method, string bucket, string key, byte[] body, System.Collections.Specialized.NameValueCollection q)
    {
        string? H(string name) => request.Headers.TryGetValues(name, out var v) ? v.FirstOrDefault() : null;
        XNamespace ns = "http://s3.amazonaws.com/doc/2006-03-01/";
        HttpResponseMessage Xml(XElement doc) =>
            WithStd(Bytes(HttpStatusCode.OK, Encoding.UTF8.GetBytes("<?xml version=\"1.0\" encoding=\"UTF-8\"?>" + doc.ToString(SaveOptions.DisableFormatting)), "application/xml"));

        if (method == "POST" && HasFlag(request.RequestUri!, "uploads"))
        {
            var id = "fake-upload-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));
            _uploads[id] = new Upload(bucket, key, new ConcurrentDictionary<int, (byte[], string)>());
            _multipartStarts.Enqueue(key);
            return Xml(new XElement(ns + "InitiateMultipartUploadResult", new XElement(ns + "Bucket", bucket), new XElement(ns + "Key", key), new XElement(ns + "UploadId", id)));
        }

        if (q["uploadId"] is not { } uploadId) return null;
        if (!_uploads.TryGetValue(uploadId, out var upload) || upload.Bucket != bucket || upload.Key != key)
        {
            return Error(HttpStatusCode.NotFound, "NoSuchUpload", method == "HEAD", key);
        }

        switch (method)
        {
            case "PUT" when q["partNumber"] is { } pn && H("x-amz-copy-source") is null:
            {
                var number = int.Parse(pn, CultureInfo.InvariantCulture);
                var data = IsChunked(request, H("x-amz-content-sha256")) ? DecodeAwsChunked(body) : body;
                var etag = "\"" + Convert.ToHexStringLower(MD5.HashData(data)) + "\"";
                upload.Parts[number] = (data, etag);
                _multipartParts.Enqueue((key, number, data.Length));
                var res = Empty(HttpStatusCode.OK);
                res.Headers.ETag = System.Net.Http.Headers.EntityTagHeaderValue.Parse(etag);
                return res;
            }

            case "POST":
            {
                var xml = IsChunked(request, H("x-amz-content-sha256")) ? DecodeAwsChunked(body) : body;
                XElement doc;
                try
                {
                    doc = XElement.Parse(Encoding.UTF8.GetString(xml));
                }
                catch (System.Xml.XmlException)
                {
                    return Error(HttpStatusCode.BadRequest, "MalformedXML", false, key);
                }

                var listed = doc.Elements().Where(e => e.Name.LocalName == "Part")
                    .Select(e => (Number: int.Parse(e.Elements().First(x => x.Name.LocalName == "PartNumber").Value, CultureInfo.InvariantCulture),
                        ETag: e.Elements().FirstOrDefault(x => x.Name.LocalName == "ETag")?.Value))
                    .ToList();
                if (listed.Count == 0 || listed.Zip(listed.Skip(1)).Any(p => p.Second.Number <= p.First.Number)) return Error(HttpStatusCode.BadRequest, "InvalidPartOrder", false, key);
                using var all = new MemoryStream();
                using var md5s = new MemoryStream();
                foreach (var (number, etag) in listed)
                {
                    if (!upload.Parts.TryGetValue(number, out var part) || (etag is not null && etag.Trim() != part.ETag)) return Error(HttpStatusCode.BadRequest, "InvalidPart", false, key);
                    all.Write(part.Data);
                    md5s.Write(MD5.HashData(part.Data));
                }

                var stored = NewObject(all.ToArray()) with { ETag = "\"" + Convert.ToHexStringLower(MD5.HashData(md5s.ToArray())) + "-" + listed.Count + "\"" };
                if (H("If-None-Match") == "*")
                {
                    if (!Objects.TryAdd((bucket, key), stored)) return Error(HttpStatusCode.PreconditionFailed, "PreconditionFailed", false, key);
                }
                else
                {
                    Objects[(bucket, key)] = stored;
                }

                _uploads.TryRemove(uploadId, out _);
                _multipartCompletes.Enqueue(key);
                return Xml(new XElement(ns + "CompleteMultipartUploadResult", new XElement(ns + "Location", $"{ServiceUrl}{bucket}/{key}"),
                    new XElement(ns + "Bucket", bucket), new XElement(ns + "Key", key), new XElement(ns + "ETag", stored.ETag)));
            }

            case "DELETE":
                _uploads.TryRemove(uploadId, out _);
                _multipartAborts.Enqueue(key);
                return Empty(HttpStatusCode.NoContent);
            default:
                return null;
        }
    }

    private HttpResponseMessage List(string bucket, string prefix, string? token, string? maxKeys)
    {
        var size = Math.Min(PageSize, maxKeys is { Length: > 0 } m ? int.Parse(m, CultureInfo.InvariantCulture) : 1000);
        var all = Keys(bucket).Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).ToList();
        var start = string.IsNullOrEmpty(token) ? 0 : int.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(token)), CultureInfo.InvariantCulture);
        var page = all.Skip(start).Take(size).ToList();
        var truncated = start + page.Count < all.Count;
        XNamespace ns = "http://s3.amazonaws.com/doc/2006-03-01/";
        var doc = new XElement(ns + "ListBucketResult",
            new XElement(ns + "Name", bucket), new XElement(ns + "Prefix", prefix), new XElement(ns + "KeyCount", page.Count),
            new XElement(ns + "MaxKeys", size), new XElement(ns + "IsTruncated", truncated ? "true" : "false"),
            string.IsNullOrEmpty(token) ? null : new XElement(ns + "ContinuationToken", token),
            truncated ? new XElement(ns + "NextContinuationToken", Convert.ToBase64String(Encoding.UTF8.GetBytes((start + page.Count).ToString(CultureInfo.InvariantCulture)))) : null,
            page.Select(k =>
            {
                var o = Objects[(bucket, k)];
                return new XElement(ns + "Contents", new XElement(ns + "Key", k),
                    new XElement(ns + "LastModified", o.LastModified.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture)),
                    new XElement(ns + "ETag", o.ETag), new XElement(ns + "Size", o.Data.Length), new XElement(ns + "StorageClass", "STANDARD"));
            }));
        return WithStd(Bytes(HttpStatusCode.OK, Encoding.UTF8.GetBytes("<?xml version=\"1.0\" encoding=\"UTF-8\"?>" + doc.ToString(SaveOptions.DisableFormatting)), "application/xml"));
    }
}

/// <summary>The two fakes by provider name (theory data), each with the real provider store built over it.</summary>
public static class FakeCloud
{
    public static TheoryData<string> Providers => new() { StorageProviders.AzureBlob, StorageProviders.S3 };

    public static FakeObjectEndpoint Endpoint(string provider) => provider switch
    {
        StorageProviders.AzureBlob => new FakeAzureBlobEndpoint(),
        StorageProviders.S3 => new FakeS3Endpoint(),
        _ => throw new ArgumentOutOfRangeException(nameof(provider)),
    };

    /// <summary>The real provider (AzureBlobFileStore or S3FileStore) over the fake; it is both IFileStore and IBackupObjectStore.</summary>
    public static object Store(FakeObjectEndpoint fake, bool withBackups = true) => fake switch
    {
        FakeAzureBlobEndpoint a => a.Store(withBackups),
        FakeS3Endpoint s => s.Store(withBackups),
        _ => throw new ArgumentOutOfRangeException(nameof(fake)),
    };

    /// <summary>The FAKE secret strings that must never appear in a URL, a log line or an answer.</summary>
    public static readonly string[] Secrets = [FakeAzureBlobEndpoint.AccountKey, FakeS3Endpoint.SecretAccessKey, "FAKE-KEY-FOR-TESTS-ONLY"];
}
