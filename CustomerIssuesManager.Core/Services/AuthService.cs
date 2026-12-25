using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Threading.Tasks;

namespace CustomerIssuesManager.Core.Services;

public class AuthService : IAuthService
{
    private readonly IDbContextFactory<AppDbContext>? _contextFactory;
    private readonly AppDbContext? _sharedContext;

    [ActivatorUtilitiesConstructor]
    public AuthService(IDbContextFactory<AppDbContext> contextFactory)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
    }

    public AuthService(AppDbContext context)
    {
        _sharedContext = context ?? throw new ArgumentNullException(nameof(context));
    }

    public async Task<Employee?> LoginByPerformanceNumberAsync(string performanceNumber)
    {
        await using var lease = await DbContextLease.AcquireAsync(_contextFactory, _sharedContext);
        return await lease.Context.Employees
            .AsNoTracking()
            .FirstOrDefaultAsync(e => e.IsActive && e.PerformanceNumber == performanceNumber);
    }
}
