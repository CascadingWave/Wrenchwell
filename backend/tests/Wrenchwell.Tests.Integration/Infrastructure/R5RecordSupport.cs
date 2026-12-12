using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Tests.Integration.Infrastructure;

/// <summary>
/// Round R5c helpers for the asset record sections (documents, warranties, parts list, cost, class fields). Uploads
/// are multipart posts built here; class default fields are data setup inserted directly (Database Engineer setup),
/// never through the class form.
/// </summary>
public static class R5Records
{
    /// <summary>A minimal synthetic PDF whose text makes each file's hash distinct.</summary>
    public static byte[] Pdf(string text) =>
        Encoding.ASCII.GetBytes($"%PDF-1.4\n1 0 obj << /Type /Catalog >> endobj\n% {text}\ntrailer << /Root 1 0 R >>\n%%EOF\n");

    public static MultipartFormDataContent Form(string? fileName, string? contentType, byte[]? bytes, IReadOnlyDictionary<string, string?>? fields = null)
    {
        var form = new MultipartFormDataContent();
        foreach (var (k, v) in fields ?? new Dictionary<string, string?>())
        {
            if (v is not null) form.Add(new StringContent(v), k);
        }

        if (bytes is not null)
        {
            var file = new ByteArrayContent(bytes);
            if (contentType is not null) file.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
            form.Add(file, "file", fileName ?? "file");
        }

        return form;
    }

    public static Task<Guid> CategoryAsync(this TestDatabase fx, Guid org, string code = "manual") => fx.ListValueAsync(org, "Document category", code);

    public static Task<HttpResponseMessage> PostDocumentAsync(ApiClient client, Guid assetId, Guid category, string title, string fileName, string contentType, byte[] bytes, string? note = null) =>
        client.PostAsync($"/api/v1/assets/{assetId}/documents", Form(fileName, contentType, bytes, new Dictionary<string, string?>
        {
            ["title"] = title, ["categoryValueId"] = category.ToString(), ["revisionNote"] = note,
        }));

    public static async Task<JsonObject> AddDocumentAsync(ApiClient client, Guid assetId, Guid category, string title, string text = "rev 1") =>
        await R3.CreatedJsonAsync(await PostDocumentAsync(client, assetId, category, title, "manual.pdf", "application/pdf", Pdf(text)));

    public static async Task<JsonObject> ReviseAsync(ApiClient client, Guid documentId, int rowVersion, string text, string? note = null) =>
        await R2.OkJsonAsync(await client.PostAsync($"/api/v1/documents/{documentId}/revisions", Form("manual-rev.pdf", "application/pdf", Pdf(text),
            new Dictionary<string, string?> { ["rowVersion"] = rowVersion.ToString(System.Globalization.CultureInfo.InvariantCulture), ["revisionNote"] = note })));

    public static object NewWarranty(string provider, DateOnly start, DateOnly end, int lead = 30, string? terms = null, Guid[]? documents = null) =>
        new { provider, startDate = start, endDate = end, terms, alertLeadDays = lead, documentIds = documents };

    /// <summary>An asset custom field definition used as a default field of <paramref name="classId"/> (data setup).</summary>
    public static Task<Guid> ClassFieldAsync(this TestDatabase fx, Guid org, Guid classId, string label, string kind, string? defaultJson = null, bool required = false,
        string? choicesJson = null) =>
        fx.RunAsync(org, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var d = new CustomFieldDefinition { OrgId = org, Id = Ids.New(), AppliesTo = "asset", Label = label, DataKind = kind, Choices = choicesJson };
            db.Add(d);
            await db.SaveChangesAsync();
            db.Add(new ClassDefaultField { OrgId = org, Id = Ids.New(), AssetClassId = classId, CustomFieldDefinitionId = d.Id, DefaultValue = defaultJson, RequiredForClass = required });
            await db.SaveChangesAsync();
            return d.Id;
        });

    public static async Task<JsonObject> ProblemAsync(HttpResponseMessage res, HttpStatusCode expected) => await R4Assets.ProblemAsync(res, expected);

    public static string FirstError(JsonObject problem, string field) => (string)problem["errors"]![field]![0]!;
}
