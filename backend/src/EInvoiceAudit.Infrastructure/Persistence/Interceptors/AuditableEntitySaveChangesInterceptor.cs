using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Domain.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace EInvoiceAudit.Infrastructure.Persistence.Interceptors;

public sealed class AuditableEntitySaveChangesInterceptor : SaveChangesInterceptor
{
    private readonly ICurrentUser _currentUser;
    private readonly TimeProvider _timeProvider;

    public AuditableEntitySaveChangesInterceptor(ICurrentUser currentUser, TimeProvider timeProvider)
    {
        _currentUser = currentUser;
        _timeProvider = timeProvider;
    }

    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        ApplyAuditColumns(eventData.Context);
        return base.SavingChanges(eventData, result);
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        ApplyAuditColumns(eventData.Context);
        return base.SavingChangesAsync(eventData, result, cancellationToken);
    }

    private void ApplyAuditColumns(DbContext? context)
    {
        if (context is null)
        {
            return;
        }

        context.ChangeTracker.DetectChanges();
        var now = _timeProvider.GetUtcNow();
        var actorId = _currentUser.UserId;

        foreach (var entry in context.ChangeTracker.Entries<IAuditableEntity>().ToList())
        {
            switch (entry.State)
            {
                case EntityState.Added:
                    StampCreation(entry, now, actorId);
                    break;
                case EntityState.Modified:
                    StampModification(entry, now, actorId);
                    break;
                case EntityState.Deleted:
                    ConvertToSoftDelete(entry, now, actorId);
                    break;
            }
        }
    }

    private static void StampCreation(EntityEntry<IAuditableEntity> entry, DateTimeOffset now, Guid? actorId)
    {
        entry.Entity.CreatedDate = now;
        entry.Entity.CreatedUser = actorId ?? entry.Entity.CreatedUser;
        entry.Entity.UpdatedDate = null;
        entry.Entity.UpdatedUser = null;
    }

    private static void StampModification(EntityEntry<IAuditableEntity> entry, DateTimeOffset now, Guid? actorId)
    {
        entry.Property(entity => entity.CreatedDate).IsModified = false;
        entry.Property(entity => entity.CreatedUser).IsModified = false;
        entry.Entity.UpdatedDate = now;
        entry.Entity.UpdatedUser = actorId;
    }

    private static void ConvertToSoftDelete(EntityEntry<IAuditableEntity> entry, DateTimeOffset now, Guid? actorId)
    {
        entry.State = EntityState.Unchanged;
        entry.Entity.Deleted = true;
        entry.Entity.UpdatedDate = now;
        entry.Entity.UpdatedUser = actorId;
        entry.Property(entity => entity.Deleted).IsModified = true;
        entry.Property(entity => entity.UpdatedDate).IsModified = true;
        entry.Property(entity => entity.UpdatedUser).IsModified = true;
    }
}
