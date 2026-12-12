using System.Text.Json;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.Modules.Work.Contracts;

namespace Wrenchwell.Tests.Unit.Run15;

/// <summary>
/// Run 15 R1 (QA, red first; spec 4.6, 3.3, 4.3, PD5, PD6; REC-03, REC-09): SigningStatementResolver.Resolve (stub until the round lands) and the
/// closed list CoreSignedKinds (built with the stubs; these pin it). Statement items follow the manifest key signing_statements
/// [{code, version, effective_from, citation, text_status placeholder|supplied, body?}]. Fixed calendar dates only.
/// </summary>
public sealed class SigningStatementAndKindsTests
{
    private static JsonElement Items(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private const string Placeholder = """[{"code":"default","version":1,"effective_from":"2027-01-04","citation":"21 CFR 11.50","text_status":"placeholder"}]""";

    private const string Supplied = """
        [{"code":"default","version":1,"effective_from":"2027-01-04","citation":"21 CFR 11.50","text_status":"placeholder"},
         {"code":"default","version":2,"effective_from":"2027-03-01","citation":"21 CFR 11.50","text_status":"supplied","body":"I sign this record as my own act (QA synthetic statement)."},
         {"code":"default","version":3,"effective_from":"2027-09-01","citation":"21 CFR 11.50","text_status":"supplied","body":"Later synthetic statement (QA)."},
         {"code":"lab","version":1,"effective_from":"2027-01-04","citation":"21 CFR 11.50","text_status":"supplied","body":"Lab statement (QA)."}]
        """;

    [Fact] // REC-09-AC1 / PD6: a placeholder item is never shown as a statement (null: the dialog shows no statement line)
    public void REC09_AC1_GivenPlaceholderItem_WhenResolved_ThenNull() =>
        Assert.Null(SigningStatementResolver.Resolve(Items(Placeholder), new DateOnly(2027, 3, 15)));

    [Fact] // REC-09-AC1: a supplied item with a body in force on the date returns its code, version and text
    public void REC09_AC1_GivenSuppliedItem_WhenResolved_ThenStatement()
    {
        var s = SigningStatementResolver.Resolve(Items(Supplied), new DateOnly(2027, 3, 15));
        Assert.Equal(new SigningStatementView("default", 2, "I sign this record as my own act (QA synthetic statement)."), s);
    }

    [Fact] // REC-02 / spec 3.3: the newest item in force wins; an item effective later is not yet in force; before the supplied item only the placeholder is in force (null)
    public void REC09_GivenVersionsOverTime_WhenResolved_ThenNewestInForce()
    {
        Assert.Null(SigningStatementResolver.Resolve(Items(Supplied), new DateOnly(2027, 2, 28)));
        Assert.Equal(2, SigningStatementResolver.Resolve(Items(Supplied), new DateOnly(2027, 8, 31))!.Version);
        Assert.Equal(3, SigningStatementResolver.Resolve(Items(Supplied), new DateOnly(2027, 9, 1))!.Version);
    }

    [Fact] // REC-09: the code selects the item; an unknown code, no items and a supplied item without a body all answer null
    public void REC09_GivenCodeOrMissingBody_WhenResolved_ThenSelectedOrNull()
    {
        Assert.Equal("Lab statement (QA).", SigningStatementResolver.Resolve(Items(Supplied), new DateOnly(2027, 3, 15), "lab")!.Text);
        Assert.Null(SigningStatementResolver.Resolve(Items(Supplied), new DateOnly(2027, 3, 15), "no_such_code"));
        Assert.Null(SigningStatementResolver.Resolve(null, new DateOnly(2027, 3, 15)));
        Assert.Null(SigningStatementResolver.Resolve(Items("""[{"code":"default","version":1,"effective_from":"2027-01-04","citation":"21 CFR 11.50","text_status":"supplied"}]"""),
            new DateOnly(2027, 3, 15)));
        Assert.Equal("signing_statements", SigningStatementResolver.Key);
    }

    // ============================================================================ CoreSignedKinds (REC-03, PD5)

    [Fact] // REC-03 / spec 4.3: the wired list is work_order (work_order, work_order_closeout, work_order_approval), work_order_step and inspection_record; nothing else
    public void REC03_GivenCoreSignedKinds_WhenRead_ThenWiredListExact()
    {
        Assert.Equal(["inspection_record", "work_order", "work_order_step"], CoreSignedKinds.SubjectsByRecordType.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(["work_order", "work_order_closeout", "work_order_approval"], CoreSignedKinds.SubjectsByRecordType["work_order"]);
        Assert.Equal(["work_order_step"], CoreSignedKinds.SubjectsByRecordType["work_order_step"]);
        Assert.Equal(["inspection_record"], CoreSignedKinds.SubjectsByRecordType["inspection_record"]);
    }

    [Theory] // REC-03: a subject maps to its record type; an unmapped subject (the organization rule decides) maps to null; document_revision and calibration_record are not offered (RC5)
    [InlineData("work_order_closeout", "work_order")]
    [InlineData("work_order_approval", "work_order")]
    [InlineData("work_order", "work_order")]
    [InlineData("work_order_step", "work_order_step")]
    [InlineData("inspection_record", "inspection_record")]
    [InlineData("work_order_permit", null)]
    [InlineData("document_revision", null)]
    [InlineData("calibration_record", null)]
    public void REC03_GivenSubject_WhenMapped_ThenRecordType(string subject, string? expected)
    {
        Assert.Equal(expected, CoreSignedKinds.RecordTypeFor(subject));
        Assert.False(CoreSignedKinds.IsCoreKind("document_revision") || CoreSignedKinds.IsCoreKind("calibration_record"));
    }
}
