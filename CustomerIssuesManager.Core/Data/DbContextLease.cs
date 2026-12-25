using Microsoft.EntityFrameworkCore;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace CustomerIssuesManager.Core.Data;

/// <summary>
/// Manages either a short-lived <see cref="AppDbContext"/> created from an
/// <see cref="IDbContextFactory{TContext}"/> (disposed at the end of the operation)
/// or a caller-owned <see cref="AppDbContext"/> (used by legacy/in-memory tests, not disposed here).
/// </summary>
internal readonly struct DbContextLease : IAsyncDisposable
{
    private readonly bool _ownsContext;

    public AppDbContext Context { get; }

    private DbContextLease(AppDbContext context, bool ownsContext)
    {
        Context = context;
        _ownsContext = ownsContext;
    }

    public static async ValueTask<DbContextLease> AcquireAsync(
        IDbContextFactory<AppDbContext>? contextFactory,
        AppDbContext? sharedContext,
        CancellationToken cancellationToken = default)
    {
        if (contextFactory != null)
        {
            var created = await contextFactory.CreateDbContextAsync(cancellationToken);
            return new DbContextLease(created, ownsContext: true);
        }

        if (sharedContext != null)
        {
            return new DbContextLease(sharedContext, ownsContext: false);
        }

        throw new InvalidOperationException("No AppDbContext or IDbContextFactory<AppDbContext> was configured.");
    }

    public ValueTask DisposeAsync()
    {
        return _ownsContext ? Context.DisposeAsync() : ValueTask.CompletedTask;
    }
}
