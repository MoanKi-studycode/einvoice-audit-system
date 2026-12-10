using EInvoiceAudit.Domain.Common;
using EInvoiceAudit.Domain.Exceptions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Metadata;

namespace EInvoiceAudit.Infrastructure.Persistence.Interceptors;

public sealed class ApplicationReferentialIntegrityInterceptor : SaveChangesInterceptor
{
    private static readonly System.Reflection.MethodInfo ExistingKeysQueryMethod =
        typeof(ApplicationReferentialIntegrityInterceptor).GetMethod(
            nameof(BuildExistingKeysQuery),
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;

    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        if (eventData.Context is { } context)
        {
            foreach (var reference in CollectUntrackedReferences(context))
            {
                var existing = BuildQuery(context, reference).ToList();
                EnsureAllReferencesExist(reference, existing);
            }
        }

        return base.SavingChanges(eventData, result);
    }

    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        if (eventData.Context is { } context)
        {
            foreach (var reference in CollectUntrackedReferences(context))
            {
                var existing = await BuildQuery(context, reference).ToListAsync(cancellationToken);
                EnsureAllReferencesExist(reference, existing);
            }
        }

        return await base.SavingChangesAsync(eventData, result, cancellationToken);
    }

    private static IReadOnlyList<PendingPrincipalReferences> CollectUntrackedReferences(DbContext context)
    {
        context.ChangeTracker.DetectChanges();
        var trackedPrincipals = IndexTrackedEntities(context);
        var pending = new Dictionary<(IEntityType PrincipalType, IProperty PrincipalKey), PendingPrincipalReferences>();

        foreach (var entry in context.ChangeTracker.Entries())
        {
            if (!RequiresReferenceValidation(entry))
            {
                continue;
            }

            foreach (var foreignKey in entry.Metadata.GetForeignKeys())
            {
                if (foreignKey.Properties.Count != 1 || foreignKey.PrincipalKey.Properties.Count != 1)
                {
                    continue;
                }

                var foreignKeyProperty = entry.Property(foreignKey.Properties[0].Name);
                if (entry.State == EntityState.Modified && !foreignKeyProperty.IsModified)
                {
                    continue;
                }

                var keyValue = foreignKeyProperty.CurrentValue;
                if (keyValue is null)
                {
                    continue;
                }

                var principalType = foreignKey.PrincipalEntityType;
                if (trackedPrincipals.TryGetValue((principalType.ClrType, keyValue), out var trackedPrincipal))
                {
                    if (IsRemoved(trackedPrincipal))
                    {
                        throw new ReferentialIntegrityException(entry.Metadata.ClrType.Name, principalType.ClrType.Name, keyValue);
                    }

                    continue;
                }

                var principalKey = foreignKey.PrincipalKey.Properties[0];
                if (!pending.TryGetValue((principalType, principalKey), out var references))
                {
                    references = new PendingPrincipalReferences(principalType, principalKey);
                    pending[(principalType, principalKey)] = references;
                }

                references.Add(keyValue, entry.Metadata.ClrType.Name);
            }
        }

        return pending.Values.ToList();
    }

    private static bool RequiresReferenceValidation(EntityEntry entry) =>
        entry.State is EntityState.Added or EntityState.Modified &&
        entry.Entity is not IAuditableEntity { Deleted: true };

    private static bool IsRemoved(EntityEntry entry) =>
        entry.State == EntityState.Deleted || entry.Entity is IAuditableEntity { Deleted: true };

    private static Dictionary<(Type, object), EntityEntry> IndexTrackedEntities(DbContext context)
    {
        var index = new Dictionary<(Type, object), EntityEntry>();
        foreach (var entry in context.ChangeTracker.Entries())
        {
            var primaryKey = entry.Metadata.FindPrimaryKey();
            if (primaryKey is not { Properties.Count: 1 })
            {
                continue;
            }

            var keyValue = entry.Property(primaryKey.Properties[0].Name).CurrentValue;
            if (keyValue is not null)
            {
                index[(entry.Metadata.ClrType, keyValue)] = entry;
            }
        }

        return index;
    }

    private static IQueryable<object> BuildQuery(DbContext context, PendingPrincipalReferences reference)
    {
        var method = ExistingKeysQueryMethod.MakeGenericMethod(reference.PrincipalType.ClrType, reference.PrincipalKey.ClrType);
        return (IQueryable<object>)method.Invoke(null, new object[] { context, reference.PrincipalKey.Name, reference.KeyValues })!;
    }

    private static IQueryable<object> BuildExistingKeysQuery<TPrincipal, TKey>(
        DbContext context,
        string keyPropertyName,
        IReadOnlyCollection<object> keyValues)
        where TPrincipal : class
    {
        var keys = keyValues.Cast<TKey>().ToList();
        var query = context.Set<TPrincipal>()
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(principal => keys.Contains(EF.Property<TKey>(principal, keyPropertyName)));

        if (typeof(IAuditableEntity).IsAssignableFrom(typeof(TPrincipal)))
        {
            query = query.Where(principal => !EF.Property<bool>(principal, nameof(IAuditableEntity.Deleted)));
        }

        return query.Select(principal => (object)EF.Property<TKey>(principal, keyPropertyName)!);
    }

    private static void EnsureAllReferencesExist(PendingPrincipalReferences reference, IReadOnlyCollection<object> existingKeys)
    {
        var existing = existingKeys.ToHashSet();
        foreach (var (keyValue, dependentEntity) in reference.References)
        {
            if (!existing.Contains(keyValue))
            {
                throw new ReferentialIntegrityException(dependentEntity, reference.PrincipalType.ClrType.Name, keyValue);
            }
        }
    }

    private sealed class PendingPrincipalReferences
    {
        private readonly Dictionary<object, string> _references = new();

        public PendingPrincipalReferences(IEntityType principalType, IProperty principalKey)
        {
            PrincipalType = principalType;
            PrincipalKey = principalKey;
        }

        public IEntityType PrincipalType { get; }
        public IProperty PrincipalKey { get; }
        public IReadOnlyCollection<object> KeyValues => _references.Keys;
        public IEnumerable<(object KeyValue, string DependentEntity)> References =>
            _references.Select(pair => (pair.Key, pair.Value));

        public void Add(object keyValue, string dependentEntity) => _references.TryAdd(keyValue, dependentEntity);
    }
}
