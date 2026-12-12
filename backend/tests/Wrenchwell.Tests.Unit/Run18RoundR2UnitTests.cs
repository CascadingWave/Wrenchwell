using Microsoft.Extensions.Options;
using Wrenchwell.Modules.Files;

namespace Wrenchwell.Tests.Unit;

/// <summary>
/// Run 18 R2 FX18-13 (C1, F1963): the ONE storage key rule (StorageKey) shared by every provider, and the Storage settings validation.
/// QA, red first: StorageKey and StorageOptions.Validate are stubs that throw NotImplementedException. The parity test proves
/// LocalFileStore.PathOf refuses exactly what StorageKey refuses (one shared rule; the 500-character limit is new, so a LocalFileStore
/// with its own regex fails it). Keys are synthetic.
/// </summary>
public sealed class Run18RoundR2UnitTests : IDisposable
{
    private static readonly string Org = "0193a7c2-1111-7000-8000-000000000001";
    private static readonly string File1 = "0193a7c2-2222-7000-8000-0000000000aa";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ww-r18r2-unit-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    public static TheoryData<string> ValidKeys => new()
    {
        $"{Org}/2026/12/{File1}",
        $"{Org}/x",
        $"{Org}/imports/a-b_c.d",
        $"{Org}/" + new string('a', 500 - 37), // exactly 500 characters
    };

    public static TheoryData<string, string> InvalidKeys => new()
    {
        { "no organization prefix", $"2026/12/{File1}" },
        { "non-GUID first segment", $"not-a-guid/2026/12/{File1}" },
        { "GUID in N format", $"{Guid.Parse(Org):N}/2026/{File1}" },
        { "organization id alone", Org },
        { "dot dot", $"{Org}/../{File1}" },
        { "dot dot at the end", $"{Org}/2026/.." },
        { "dot", $"{Org}/./{File1}" },
        { "empty segment", $"{Org}//{File1}" },
        { "trailing slash", $"{Org}/2026/" },
        { "backslash", $"{Org}/2026\\{File1}" },
        { "backslash traversal", $"{Org}/..\\..\\x" },
        { "URL-encoded traversal", $"{Org}/%2e%2e/{File1}" },
        { "URL-encoded slash", $"{Org}/a%2fb" },
        { "leading slash", $"/{Org}/2026/{File1}" },
        { "space", $"{Org}/a b" },
        { "non-ASCII letter", $"{Org}/caf\u00e9" },
        { "colon", $"{Org}/c:x" },
        { "empty", string.Empty },
        { "over 500 characters", $"{Org}/" + new string('a', 501 - 37) },
    };

    // ------------------------------------------------------------------------------------------------ StorageKey (file keys)

    [Theory] // FX18-13 AC1: a file key "{org_id}/..." with letter, digit, dot, dash and underscore segments, at most 500 characters, is valid
    [MemberData(nameof(ValidKeys))]
    public void FX18_13_AC1_GivenValidFileKey_WhenValidated_ThenAccepted(string key)
    {
        Assert.True(key.Length <= 500);
        StorageKey.Validate(key);
        Assert.True(StorageKey.IsValid(key));
    }

    [Theory] // FX18-13 AC1: every malformed or escaping key is refused with an ArgumentException (and IsValid is false)
    [MemberData(nameof(InvalidKeys))]
    public void FX18_13_AC1_GivenInvalidFileKey_WhenValidated_ThenArgumentException(string why, string key)
    {
        var ex = Assert.ThrowsAny<ArgumentException>(() => StorageKey.Validate(key));
        Assert.False(StorageKey.IsValid(key), why);
        Assert.IsNotType<NotImplementedException>(ex);
    }

    [Fact] // FX18-13 AC1: a null key is refused (never a NullReferenceException)
    public void FX18_13_AC1_GivenNullKey_WhenValidated_ThenArgumentException()
    {
        Assert.ThrowsAny<ArgumentException>(() => StorageKey.Validate(null!));
        Assert.False(StorageKey.IsValid(null!));
    }

    // ------------------------------------------------------------------------------------------------ StorageKey (backup keys)

    [Theory] // FX18-13 AC1 / FX18-16: a backup key "{folder}/{file}" with the same segment rule and no organization prefix is valid
    [InlineData("wrenchwell-backup-x-20261208T000000Z/SHA256SUMS")]
    [InlineData("wrenchwell-backup-x-20261208T000000Z/database.dump")]
    [InlineData("wrenchwell-backup-x-20261208T000000Z/files.tar")]
    public void FX18_13_AC1_GivenValidBackupKey_WhenValidated_ThenAccepted(string key) => StorageKey.ValidateBackup(key);

    [Theory] // FX18-13 AC1 / FX18-16: a backup key that escapes, is a single segment, or has an empty or illegal segment is refused
    [InlineData("../x")]
    [InlineData("wrenchwell-backup-x/../x")]
    [InlineData("wrenchwell-backup-x/./x")]
    [InlineData("SHA256SUMS")]
    [InlineData("wrenchwell-backup-x")]
    [InlineData("wrenchwell-backup-x//x")]
    [InlineData("/wrenchwell-backup-x/x")]
    [InlineData("wrenchwell-backup-x/")]
    [InlineData("wrenchwell-backup-x\\x")]
    [InlineData("wrenchwell-backup-x/%2e%2e")]
    [InlineData("wrenchwell-backup-x/a b")]
    [InlineData("")]
    public void FX18_13_AC1_GivenInvalidBackupKey_WhenValidated_ThenArgumentException(string key)
    {
        var ex = Assert.ThrowsAny<ArgumentException>(() => StorageKey.ValidateBackup(key));
        Assert.IsNotType<NotImplementedException>(ex);
    }

    // ------------------------------------------------------------------------------------------------ parity with LocalFileStore

    [Fact] // FX18-13 AC2: LocalFileStore.PathOf refuses exactly what StorageKey refuses (one shared rule, the Local code path otherwise unchanged)
    public void FX18_13_AC2_GivenEveryTestKey_WhenLocalPathOfAndStorageKeyCompared_ThenSameVerdict()
    {
        var local = new LocalFileStore(Options.Create(new FileStoreOptions { Root = _root }));
        var keys = ValidKeys.Select(r => (string)r.Data).Concat(InvalidKeys.Select(r => r.Data.Item2)).ToList();
        var mismatches = new List<string>();
        foreach (var key in keys)
        {
            bool localAccepts;
            try
            {
                var path = local.PathOf(key);
                Assert.StartsWith(Path.GetFullPath(_root), path, StringComparison.OrdinalIgnoreCase);
                localAccepts = true;
            }
            catch (ArgumentException)
            {
                localAccepts = false;
            }

            if (localAccepts != StorageKey.IsValid(key)) mismatches.Add($"{key[..Math.Min(key.Length, 60)]} (local {(localAccepts ? "accepts" : "refuses")})");
        }

        Assert.True(mismatches.Count == 0, "LocalFileStore.PathOf and StorageKey disagree on: " + string.Join("; ", mismatches));
    }

    // ------------------------------------------------------------------------------------------------ StorageOptions.Validate

    private static StorageOptions Azure(Action<AzureBlobStorageOptions> set)
    {
        var o = new StorageOptions { Provider = StorageProviders.AzureBlob };
        set(o.AzureBlob);
        return o;
    }

    private static StorageOptions S3(Action<S3StorageOptions> set)
    {
        var o = new StorageOptions { Provider = StorageProviders.S3 };
        set(o.S3);
        return o;
    }

    private static void Names(IReadOnlyList<string> problems, params string[] names)
    {
        foreach (var n in names) Assert.True(problems.Any(p => p.Contains(n, StringComparison.Ordinal)), $"a problem names {n}; got [{string.Join(" | ", problems)}]");
    }

    [Fact] // FX18-13 AC3: the default provider is Local and needs no Storage setting (the local default is unchanged)
    public void FX18_13_AC3_GivenDefaultOptions_WhenValidated_ThenLocalAndNoProblems()
    {
        var o = new StorageOptions();
        Assert.Equal(StorageProviders.Local, o.Provider);
        Assert.Empty(o.Validate());
    }

    [Fact] // FX18-13 AC3: AzureBlob without a container names Storage:AzureBlob:Container
    public void FX18_13_AC3_GivenAzureBlobWithoutContainer_WhenValidated_ThenContainerNamed() =>
        Names(Azure(a => a.ServiceUri = "https://fakeaccount.blob.core.windows.net").Validate(), "Storage:AzureBlob:Container");

    [Fact] // FX18-13 AC3: AzureBlob with neither a service address (managed identity) nor a connection string file names both
    public void FX18_13_AC3_GivenAzureBlobWithoutServiceUriOrConnectionStringFile_WhenValidated_ThenBothNamed() =>
        Names(Azure(a => a.Container = "files").Validate(), "Storage:AzureBlob:ServiceUri", "Storage:AzureBlob:ConnectionStringFile");

    [Fact] // FX18-13 AC3 (control): a complete AzureBlob setting (managed identity) has no problem
    public void FX18_13_AC3_GivenCompleteAzureBlob_WhenValidated_ThenNoProblems()
    {
        Assert.Empty(Azure(a => { a.ServiceUri = "https://fakeaccount.blob.core.windows.net"; a.Container = "files"; }).Validate());
        Assert.Empty(Azure(a => { a.ConnectionStringFile = @"C:\fake\azure.conn"; a.Container = "files"; }).Validate());
    }

    [Fact] // FX18-13 AC3: S3 without a bucket names Storage:S3:Bucket
    public void FX18_13_AC3_GivenS3WithoutBucket_WhenValidated_ThenBucketNamed() =>
        Names(S3(s => s.Region = "us-east-1").Validate(), "Storage:S3:Bucket");

    [Fact] // FX18-13 AC3: S3 with only one of the two key files names the missing one (both or neither)
    public void FX18_13_AC3_GivenS3WithOneKeyFile_WhenValidated_ThenTheOtherNamed()
    {
        Names(S3(s => { s.Bucket = "fake-files"; s.Region = "us-east-1"; s.AccessKeyIdFile = @"C:\fake\id"; }).Validate(), "Storage:S3:SecretAccessKeyFile");
        Names(S3(s => { s.Bucket = "fake-files"; s.Region = "us-east-1"; s.SecretAccessKeyFile = @"C:\fake\secret"; }).Validate(), "Storage:S3:AccessKeyIdFile");
    }

    [Fact] // FX18-13 AC3 (control): a complete S3 setting (task role, or both key files) has no problem
    public void FX18_13_AC3_GivenCompleteS3_WhenValidated_ThenNoProblems()
    {
        Assert.Empty(S3(s => { s.Bucket = "fake-files"; s.Region = "us-east-1"; }).Validate());
        Assert.Empty(S3(s => { s.Bucket = "fake-files"; s.Region = "us-east-1"; s.AccessKeyIdFile = @"C:\fake\id"; s.SecretAccessKeyFile = @"C:\fake\secret"; }).Validate());
    }

    [Fact] // FX18-13 AC3: an unknown provider names Storage:Provider
    public void FX18_13_AC3_GivenUnknownProvider_WhenValidated_ThenProviderNamed() =>
        Names(new StorageOptions { Provider = "Ftp" }.Validate(), "Storage:Provider");
}
