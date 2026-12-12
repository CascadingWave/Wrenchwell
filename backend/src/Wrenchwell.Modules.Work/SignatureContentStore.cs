using System.Text.Json.Nodes;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// Run 9 R3 (PEN-19, D33, K519): the canonical content a work-order signature hashed, stored append-only in app.signature_content (one row per
/// signature), so a later verify can tell "the record changed after signing" from "the stored content was altered". The sealed app.signature row
/// is never updated; the content is a separate insert in the signing's transaction.
/// </summary>
internal static class SignatureContentStore
{
    public const string HashAlg = Run9RecordValues.HashAlg;
    public const string PersonActor = R3Values.PersonActor;

    public static async Task StoreAsync(AppDbContext db, Signature signature, JsonObject content, CancellationToken ct)
    {
        db.Add(new SignatureContent { Id = Ids.New(), SignatureId = signature.Id, SignedContent = content.ToJsonString(), HashAlg = HashAlg });
        await db.SaveChangesAsync(ct);
    }
}
