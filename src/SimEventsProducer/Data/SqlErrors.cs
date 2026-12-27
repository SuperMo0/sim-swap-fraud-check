namespace SimEventsProducer.Data;

/// <summary>
/// SQL Server error numbers this service handles
/// (<see href="https://learn.microsoft.com/sql/relational-databases/errors-events/database-engine-events-and-errors"/>).
/// </summary>
internal static class SqlErrors
{
    /// <summary>A statement waited longer than <c>LOCK_TIMEOUT</c>.</summary>
    public const int LockTimeout = 1222;

    /// <summary>A row breaks a primary key or unique constraint.</summary>
    public const int DuplicateKey = 2627;

    /// <summary>A row breaks a unique index that is not a constraint.</summary>
    public const int DuplicateIndexKey = 2601;
}
