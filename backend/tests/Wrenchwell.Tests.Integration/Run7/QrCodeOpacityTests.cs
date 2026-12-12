using System.Text.RegularExpressions;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run3.R7aQa;
using static Wrenchwell.Tests.Integration.Run3.WoQa;

namespace Wrenchwell.Tests.Integration.Run7;

/// <summary>
/// The structural opacity check of a work order QR code (CO-R7-4; WOM-39, F127): it cannot flake. Shape 12 base64url characters; never the
/// full order number, never the organization code, never the order's full digit run (6 digits or more: a random 12-character code holds a
/// given 6-character run with probability about 7 x 64^-6, 1.6e-10); several codes of the same organization are pairwise distinct and share
/// no common 6-character prefix (about 2^-36). The removed Run 3 check compared a ONE-digit string ("1" for WO-000001), which a random code
/// contains about 17 percent of the time.
/// </summary>
public static class QrOpacity
{
    private static readonly Regex Shape = new("^[A-Za-z0-9_-]{12}$", RegexOptions.CultureInvariant);

    public static void AssertOpaque(IReadOnlyList<(string Code, string Number)> orders, string orgCode)
    {
        foreach (var (code, number) in orders)
        {
            Assert.Matches(Shape, code);
            Assert.DoesNotContain(number, code, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(orgCode, code, StringComparison.OrdinalIgnoreCase);
            var digits = new string([.. number.Where(char.IsDigit)]);
            if (digits.Length >= 6) Assert.DoesNotContain(digits, code, StringComparison.Ordinal);
        }

        if (orders.Count < 2) return;
        var codes = orders.Select(o => o.Code).ToList();
        Assert.True(codes.Distinct(StringComparer.Ordinal).Count() == codes.Count, "codes are pairwise distinct: " + string.Join(", ", codes));
        var prefix = codes[0][..6];
        Assert.False(codes.All(c => c.StartsWith(prefix, StringComparison.Ordinal)), "codes share no common 6-character prefix: " + string.Join(", ", codes));
    }
}

/// <summary>
/// Run 7 round R1a, CO-R7-4 (test defect; the generator WorkOrderLinks.NewQrCode is not changed): the flake of Run3 QrLinkTests.WOM39_AC1_AC2
/// is demonstrated (AC1), the replaced test is proven deterministic over 200 looped runs (AC2), opacity stays asserted structurally with a
/// mutation check of the checker (AC3). AC4 is the Run 3 QrLinkTests class run whole. Synthetic data only.
/// </summary>
public sealed class QrCodeOpacityTests(TestDatabase fx)
{
    [Fact] // CO-R7-4-AC1 (the defect, demonstrated): the removed assertion "the code does not contain the order number's digits without leading zeros" ("1" for WO-000001) is false for some of 200 generated codes (about 1 - 0.83^200 of at least one)
    public void CO_R7_4_AC1_GivenOneDigitNumber_When200CodesGenerated_ThenTheOldAssertionFailsOnSome()
    {
        var oldDigitString = new string([.. "WO-000001".Where(char.IsDigit)]).TrimStart('0');
        Assert.Equal("1", oldDigitString);

        var failing = Enumerable.Range(0, 200).Select(_ => WorkOrderLinks.NewQrCode()).Count(code => code.Contains(oldDigitString, StringComparison.Ordinal));

        Assert.True(failing > 0, "the old one-digit assertion fails on at least one of 200 draws (it is the flake)");
    }

    [Fact] // CO-R7-4 unit (T-U): NewQrCode() called 1000 times yields 12-character base64url strings, 1000 distinct values; it takes no input, so no order data can reach it
    public void CO_R7_4_GivenGenerator_When1000CodesDrawn_ThenShapeAndAllDistinct()
    {
        var codes = Enumerable.Range(0, 1000).Select(_ => WorkOrderLinks.NewQrCode()).ToList();

        Assert.All(codes, c => Assert.True(WorkOrderLinks.IsQrCode(c), "shape: " + c));
        Assert.All(codes, c => Assert.Equal(WorkOrderLinks.CodeLength, c.Length));
        Assert.Equal(1000, codes.Distinct(StringComparer.Ordinal).Count());
        Assert.Empty(typeof(WorkOrderLinks).GetMethod(nameof(WorkOrderLinks.NewQrCode))!.GetParameters());
    }

    [Fact] // CO-R7-4-AC2: the fixed WOM39_AC1_AC2 body run 200 times in one process: 200 of 200 pass, each code resolves to its order (status approved) and is structurally opaque
    public async Task CO_R7_4_AC2_GivenFixedOpacityCheck_WhenRun200Times_ThenAllPass()
    {
        var x = await SetupAsync(fx, "r7-qr-loop");
        for (var i = 0; i < 200; i++)
        {
            var (wo, view) = await OrderInAsync(fx, x, "approved");
            var code = (string)view["qrCode"]!;
            QrOpacity.AssertOpaque([(code, (string)view["number"]!)], x.O.Org.Code);
            var hit = await OkAsync(await ByCodeAsync(x.Admin, code), $"resolve by code (run {i + 1})");
            Assert.Equal(wo, Id(hit));
            Assert.Equal("approved", (string?)hit["status"]);
        }
    }

    [Fact] // CO-R7-4-AC3: three orders created back to back: codes pairwise distinct, 12-character base64url, without the number or the organization code, no common long prefix
    public async Task CO_R7_4_AC3_GivenThreeOrdersBackToBack_WhenCodesCompared_ThenStructurallyOpaque()
    {
        var x = await SetupAsync(fx, "r7-qr-three");
        var orders = new List<(string Code, string Number)>();
        for (var i = 0; i < 3; i++)
        {
            var (_, view) = await OrderInAsync(fx, x, "approved");
            orders.Add(((string)view["qrCode"]!, (string)view["number"]!));
        }

        QrOpacity.AssertOpaque(orders, x.O.Org.Code);
    }

    [Fact] // CO-R7-4-AC3 (mutation check of the checker): a deliberately broken generator that embeds the order number, or derives codes from consecutive numbers, fails the check
    public void CO_R7_4_AC3_GivenBrokenGenerator_WhenChecked_ThenTheCheckFails()
    {
        string Embedding(string number) => (new string([.. number.Where(char.IsDigit)]) + WorkOrderLinks.NewQrCode())[..12];
        string Derived(string number) => ("WOQR" + new string([.. number.Where(char.IsDigit)]) + "zz")[..12];
        var numbers = new[] { "WO-000101", "WO-000102", "WO-000103" };

        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => QrOpacity.AssertOpaque([.. numbers.Select(n => (Embedding(n), n))], "qa-org"));
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => QrOpacity.AssertOpaque([.. numbers.Select(n => (Derived(n), n))], "qa-org"));
        QrOpacity.AssertOpaque([.. numbers.Select(n => (WorkOrderLinks.NewQrCode(), n))], "qa-org"); // control: the real generator passes
    }
}
