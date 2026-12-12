namespace Wrenchwell.SharedKernel;

/// <summary>List paging defaults shared by the modules (a display default, not a rule-governed threshold).</summary>
public static class Paging
{
    /// <summary>Rows per page when the caller does not ask for a size.</summary>
    public const int DefaultPageSize = 25;
}
