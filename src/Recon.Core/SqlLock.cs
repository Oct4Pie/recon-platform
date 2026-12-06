using Microsoft.EntityFrameworkCore;

namespace Recon.Core;

internal static class SqlLock
{
    public static Task AcquireAsync(ReconDb db, string resource, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            DECLARE @result int;
            EXEC @result = sys.sp_getapplock @Resource = {resource},
                @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 15000;
            IF @result < 0 THROW 51001, 'Could not acquire reconciliation lock', 1;
            """, ct);
}

public sealed class InputException(string message) : Exception(message);
public sealed class ConflictException(string message) : Exception(message);
public sealed class MissingException(string message) : Exception(message);
public sealed class ForbiddenException(string message) : Exception(message);
