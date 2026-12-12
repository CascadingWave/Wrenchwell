using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Hosting;
using Wrenchwell.Modules.Files.Contracts;
using Wrenchwell.Modules.Purchasing;
using Wrenchwell.Modules.Purchasing.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Tools;

/// <summary>
/// Run 5 round R4 development seed for purchasing (K240; synthetic data only), organization "acme", through the product services only (no SQL),
/// idempotent: three vendors with a contact, part links, prices and an insurance certificate (one of them expired, so the insurance banner and
/// filter have an example), one requisition awaiting approval (raised by Robin Storeroom at North Plant) and one open purchase order (raised by
/// Robin, approved as a requisition by Morgan Supervisor, the order approved and recorded as sent). Runs after DevSeed.Inventory.cs (parts,
/// storerooms and the two people). Each step runs as the person it belongs to (duty separation is real).
/// </summary>
public static class DevSeedPurchasing
{
    private sealed record SeedVendor(string Name, string Terms, string Contact, string Email, string Phone, int CertificateDays, (string Part, decimal Price, int Lead, bool Preferred)[] Parts);

    private static readonly SeedVendor[] Vendors =
    [
        new("Valley Supply", "Net 30", "Kim Orders", "orders@valley-supply.test", "+1 555 0101", 240,
            [("FLT-AHU-2424", 6.85m, 7, true), ("FLT-AHU-2025", 6.40m, 7, true), ("FST-HB-M10-40", 0.42m, 5, true), ("FST-NUT-M10", 0.09m, 5, true), ("LUB-GRS-EP2", 4.60m, 5, true),
             ("LUB-SPRAY-400", 6.20m, 5, true), ("OTH-GLOVE-NIT", 12.00m, 3, true)]),
        new("Northfield Bearing Co", "Net 45", "Dana Counter", "sales@northfield-bearing.test", "+1 555 0102", 120,
            [("BRG-6204-2RS", 7.40m, 10, true), ("BRG-6205-2RS", 8.15m, 10, true), ("BRG-UCP205", 24.90m, 14, true), ("BLT-A42", 11.25m, 14, true), ("BLT-B55", 14.60m, 14, true)]),
        new("Prairie Fasteners", "Net 30", "Lee Yard", "desk@prairie-fasteners.test", "+1 555 0103", -20,
            [("FST-HB-M10-40", 0.39m, 10, false), ("FST-WSH-M10", 0.05m, 10, true)]),
    ];

    public static async Task RunAsync(IServiceProvider root, Guid orgId, string orgCode, CancellationToken ct = default)
    {
        if (orgCode != "acme") return;
        var uow = root.GetRequiredService<IUnitOfWork>();

        // 1. vendors, contacts, certificates, part links and prices (system actor: organization-wide objects)
        var vendors = await uow.RunAsync(orgId, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var svc = sp.GetRequiredService<VendorService>();
            var files = sp.GetRequiredService<IFileService>();
            var today = DateOnly.FromDateTime(DateTime.UtcNow);
            var done = new List<string>();
            foreach (var v in Vendors)
            {
                var key = PurchasingText.NameKey(v.Name);
                if (await db.Set<Vendor>().AnyAsync(x => x.NameKey == key, ct)) continue;
                var view = await svc.CreateAsync(new VendorBody(v.Name, v.Terms, null, "Development seed vendor", true, null), ct);
                await svc.AddContactAsync(view.Id, new ContactBody(v.Contact, "Orders", v.Email, v.Phone, true, null), ct);
                var cert = Encoding.UTF8.GetBytes($"Synthetic certificate of insurance for {v.Name} (development seed; not a real document).\n");
                var stored = await files.StoreAsync($"insurance-{key.Replace(' ', '-')}.txt", "text/plain", cert, PurchasingEntityTypes.InsuranceCertificate, view.Id, ct);
                var expires = today.AddDays(v.CertificateDays);
                await svc.AddCertificateAsync(view.Id, stored.Id, new CertificateFields("Synthetic Mutual", $"DEV-{key[..3].ToUpperInvariant()}-001", expires.AddYears(-1), expires), ct);
                foreach (var (number, price, lead, preferred) in v.Parts)
                {
                    var partKey = number.ToLowerInvariant();
                    var part = await db.Set<Part>().Where(p => p.PartNumberKey == partKey && p.Status == "active").Select(p => (Guid?)p.Id).FirstOrDefaultAsync(ct);
                    if (part is not { } pid) continue;
                    await svc.AddPartLinkAsync(view.Id, new PartLinkBody(pid, lead, null, null, null, preferred), ct);
                    await svc.RecordPriceAsync(view.Id, new PriceBody(pid, price, today.AddDays(-30), null), ct);
                }

                done.Add(v.CertificateDays < 0 ? $"vendor {v.Name} (insurance expired)" : $"vendor {v.Name}");
            }

            return done;
        }, ct);
        Console.WriteLine(vendors.Count == 0 ? "acme vendors already seeded; left unchanged" : "acme purchasing demo data seeded: " + string.Join(", ", vendors));

        // 2. the requisition awaiting approval and the open purchase order (each step as its person)
        var ids = await uow.RunAsync(orgId, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var robin = await db.Set<AppUser>().Where(u => u.EmailNormalized == "storeroom@acme.test").Select(u => (Guid?)u.Id).FirstOrDefaultAsync(ct);
            var morgan = await db.Set<AppUser>().Where(u => u.EmailNormalized == "supervisor@acme.test").Select(u => (Guid?)u.Id).FirstOrDefaultAsync(ct);
            var avery = await db.Set<AppUser>().Where(u => u.EmailNormalized == "admin@acme.test").Select(u => (Guid?)u.Id).FirstOrDefaultAsync(ct);
            var north = await db.Set<LocationNode>().Where(n => n.Name == "North Plant" && n.IsRoot).Select(n => (Guid?)n.Id).FirstOrDefaultAsync(ct);
            var room = north is null ? null : await db.Set<StockLocation>().Where(l => l.Kind == "storeroom" && l.SiteId == north && l.CodeKey == "np-stores" && l.Status == "active")
                .Select(l => (Guid?)l.Id).FirstOrDefaultAsync(ct);
            var any = robin is not null && await db.Set<Requisition>().AnyAsync(r => r.RequesterUserId == robin, ct);
            return (Robin: robin, Morgan: morgan, Avery: avery, Site: north, Room: room, Done: any);
        }, ct);
        if (ids.Robin is not { } robin || ids.Morgan is not { } morgan || ids.Avery is not { } avery || ids.Site is not { } site || ids.Room is not { } room)
        {
            Console.WriteLine("acme purchasing documents skipped: run DevSeed.Inventory first (people, storeroom)");
            return;
        }

        if (ids.Done)
        {
            Console.WriteLine("acme requisition and purchase order already seeded; left unchanged");
            return;
        }

        var needed = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(14);
        var awaiting = await AsAsync(uow, orgId, robin, "Robin Storeroom", async sp =>
        {
            var reqs = sp.GetRequiredService<RequisitionService>();
            var lines = await LinesAsync(sp, room, needed, ("FLT-AHU-2424", 24m, 6.85m));
            var vendor = await VendorIdAsync(sp, "Valley Supply");
            var r = await reqs.CreateAsync(new RequisitionBody("standard", site, vendor, null, needed, "Air filters for the quarterly change-out (development seed)", lines, null), ct);
            await reqs.SubmitAsync(r.Id, new SubmitBody(null), ct);
            return r.Number;
        }, ct);

        var forOrder = await AsAsync(uow, orgId, robin, "Robin Storeroom", async sp =>
        {
            var reqs = sp.GetRequiredService<RequisitionService>();
            var lines = await LinesAsync(sp, room, needed, ("BRG-6204-2RS", 10m, 7.40m), ("BLT-A42", 6m, 11.25m));
            var vendor = await VendorIdAsync(sp, "Northfield Bearing Co");
            var r = await reqs.CreateAsync(new RequisitionBody("standard", site, vendor, null, needed, "Bearings and belts for the pump overhaul (development seed)", lines, null), ct);
            await reqs.SubmitAsync(r.Id, new SubmitBody(null), ct);
            return r.Id;
        }, ct);

        await AsAsync(uow, orgId, morgan, "Morgan Supervisor", async sp =>
        {
            var reqs = sp.GetRequiredService<RequisitionService>();
            var shown = await reqs.GetAsync(forOrder, ct); // CO-R6-7 item 7: approve sends the row version and the amount reviewed
            await reqs.ApproveAsync(forOrder, new ApproveBody(true, shown.RowVersion, shown.TotalUsd, null), ct);
            return 0;
        }, ct);

        var order = await AsAsync(uow, orgId, robin, "Robin Storeroom", async sp =>
        {
            var pos = sp.GetRequiredService<PurchaseOrderService>();
            var created = await pos.CreateFromRequisitionAsync(forOrder, new CreateOrdersBody(null, null), ct);
            return created[0];
        }, ct);

        // Gate 4 (K256): the order's approver differs from its creator - Avery approves Robin's order, then Robin records the send
        await AsAsync(uow, orgId, avery, "Avery Admin", async sp =>
        {
            await sp.GetRequiredService<PurchaseOrderService>().ApproveAsync(order.Id, new PoApproveBody(null, null), ct);
            return 0;
        }, ct);

        await AsAsync(uow, orgId, robin, "Robin Storeroom", async sp =>
        {
            await sp.GetRequiredService<PurchaseOrderService>().SendAsync(order.Id, new PoSendBody(SendMethods.Printed, null, null), ct);
            return 0;
        }, ct);
        Console.WriteLine($"acme purchasing documents seeded: requisition {awaiting} awaiting approval, purchase order {order.Number} sent (open)");
    }

    private static Task<T> AsAsync<T>(IUnitOfWork uow, Guid orgId, Guid userId, string name, Func<IServiceProvider, Task<T>> work, CancellationToken ct) =>
        uow.RunAsync(orgId, sp =>
        {
            sp.GetRequiredService<ActorContext>().SetUser(orgId, userId, name, null);
            return work(sp);
        }, ct);

    private static async Task<Guid?> VendorIdAsync(IServiceProvider sp, string name)
    {
        var key = PurchasingText.NameKey(name);
        return await sp.GetRequiredService<AppDbContext>().Set<Vendor>().Where(v => v.NameKey == key && v.Status == "active").Select(v => (Guid?)v.Id).FirstOrDefaultAsync();
    }

    private static async Task<List<RequisitionLineBody>> LinesAsync(IServiceProvider sp, Guid room, DateOnly needed, params (string Part, decimal Qty, decimal Price)[] lines)
    {
        var db = sp.GetRequiredService<AppDbContext>();
        var result = new List<RequisitionLineBody>();
        foreach (var (number, qty, price) in lines)
        {
            var key = number.ToLowerInvariant();
            var part = await db.Set<Part>().Where(p => p.PartNumberKey == key && p.Status == "active").Select(p => new { p.Id, p.Description }).FirstAsync();
            result.Add(new RequisitionLineBody(null, part.Id, part.Description, qty, null, null, price, null, room, needed));
        }

        return result;
    }
}
