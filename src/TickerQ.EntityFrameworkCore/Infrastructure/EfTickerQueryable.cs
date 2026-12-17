using System;
using System.Linq;
using System.Linq.Expressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using TickerQ.EntityFrameworkCore.DbContextFactory;
using TickerQ.Utilities.Enums;
using TickerQ.Utilities.Interfaces;
using TickerQ.Utilities.Models;

namespace TickerQ.EntityFrameworkCore.Infrastructure
{
    internal class EfTickerQueryable<TDbContext, TEntity> : ITickerProjectionQueryable<TEntity>
        where TDbContext : DbContext
        where TEntity : class
    {
        private readonly IServiceProvider _serviceProvider;
        private readonly Func<IQueryable<TEntity>, TickerRelation[], IQueryable<TEntity>> _relationApplier;
        private readonly Func<IQueryable<TEntity>, IQueryable<TEntity>> _pipeline;

        internal EfTickerQueryable(
            IServiceProvider serviceProvider,
            Func<IQueryable<TEntity>, TickerRelation[], IQueryable<TEntity>> relationApplier = null,
            Func<IQueryable<TEntity>, IQueryable<TEntity>> pipeline = null)
        {
            _serviceProvider = serviceProvider;
            _relationApplier = relationApplier;
            _pipeline = pipeline ?? (q => q);
        }

        private EfTickerQueryable<TDbContext, TEntity> Append(Func<IQueryable<TEntity>, IQueryable<TEntity>> step)
        {
            var currentPipeline = _pipeline;
            return new EfTickerQueryable<TDbContext, TEntity>(
                _serviceProvider,
                _relationApplier,
                q => step(currentPipeline(q)));
        }

        public ITickerQueryable<TEntity> Where(Expression<Func<TEntity, bool>> predicate)
            => Append(q => q.Where(predicate));

        public ITickerQueryable<TEntity> WithRelated(params TickerRelation[] relations)
        {
            if (_relationApplier == null)
                return this;

            var applier = _relationApplier;
            var rels = relations;
            return Append(q => applier(q, rels));
        }

        public ITickerQueryable<TEntity> OrderBy<TKey>(Expression<Func<TEntity, TKey>> keySelector)
            => Append(q => q.OrderBy(keySelector));

        public ITickerQueryable<TEntity> OrderByDescending<TKey>(Expression<Func<TEntity, TKey>> keySelector)
            => Append(q => q.OrderByDescending(keySelector));

        public ITickerQueryable<TEntity> Skip(int count)
            => Append(q => q.Skip(count));

        public ITickerQueryable<TEntity> Take(int count)
            => Append(q => q.Take(count));

        public ITickerQueryable<TEntity> AsNoTracking()
            => Append(q => q.AsNoTracking());

        public Task<TEntity[]> ToArrayAsync(CancellationToken cancellationToken = default)
            => ReadAsync((query, ct) => query.ToArrayAsync(ct), cancellationToken);

        public Task<TEntity> FirstOrDefaultAsync(CancellationToken cancellationToken = default)
            => ReadAsync((query, ct) => query.FirstOrDefaultAsync(ct), cancellationToken);

        public Task<int> CountAsync(CancellationToken cancellationToken = default)
            => ReadAsync((query, ct) => query.CountAsync(ct), cancellationToken);

        public Task<PaginationResult<TEntity>> ToPaginatedAsync(
            int pageNumber, int pageSize, CancellationToken cancellationToken = default)
        {
            pageNumber = Math.Max(1, pageNumber);
            pageSize = Math.Clamp(pageSize, 1, 1000);
            return ReadAsync(async (query, ct) =>
            {
                var count = await query.CountAsync(ct).ConfigureAwait(false);
                var items = await query.Skip((pageNumber - 1) * pageSize).Take(pageSize)
                    .ToListAsync(ct).ConfigureAwait(false);
                return new PaginationResult<TEntity>(items, count, pageNumber, pageSize);
            }, cancellationToken);
        }

        public Task<TResult[]> ToArrayAsync<TResult>(Expression<Func<TEntity, TResult>> selector,
            CancellationToken cancellationToken = default)
            => ReadAsync((query, ct) => query.AsNoTracking().Select(selector).ToArrayAsync(ct), cancellationToken);

        public Task<PaginationResult<TResult>> ToPaginatedAsync<TResult>(Expression<Func<TEntity, TResult>> selector,
            int pageNumber, int pageSize, CancellationToken cancellationToken = default)
        {
            pageNumber = Math.Max(1, pageNumber);
            pageSize = Math.Clamp(pageSize, 1, 1000);
            return ReadAsync(async (query, ct) =>
            {
                query = query.AsNoTracking();
                var count = await query.CountAsync(ct).ConfigureAwait(false);
                var items = await query.Skip((pageNumber - 1) * pageSize).Take(pageSize)
                    .Select(selector).ToArrayAsync(ct).ConfigureAwait(false);
                return new PaginationResult<TResult>(items, count, pageNumber, pageSize);
            }, cancellationToken);
        }

        // Reading a running chain can lose a deadlock to the scheduler updating its steps.
        // Replay only self-contained reads, never an ambient transaction or an exhausted EF strategy.
        private async Task<TResult> ReadAsync<TResult>(
            Func<IQueryable<TEntity>, CancellationToken, Task<TResult>> read, CancellationToken cancellationToken)
        {
            const int maxAttempts = 3;
            for (var attempt = 1; ; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    using var session = await DbContextLease<TDbContext>.CreateAsync(_serviceProvider, cancellationToken)
                        .ConfigureAwait(false);
                    return await read(_pipeline(session.Context.Set<TEntity>()), cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (attempt < maxAttempts && !cancellationToken.IsCancellationRequested &&
                    ex is not (OperationCanceledException or RetryLimitExceededException) &&
                    System.Transactions.Transaction.Current == null && RelationalTransactionConflicts.IsConflictInChain(ex))
                {
                    await Task.Delay(Random.Shared.Next(10, 50 * attempt), cancellationToken).ConfigureAwait(false);
                }
            }
        }
    }
}
