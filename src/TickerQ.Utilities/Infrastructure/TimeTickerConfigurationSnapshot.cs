using System;
using System.Collections.Generic;
using TickerQ.Utilities.Entities;

namespace TickerQ.Utilities.Infrastructure;

// Configuration writes may change configuration only. Runtime transitions use the
// acquisition-fenced provider methods, never a detached full-row replacement.
internal static class TimeTickerConfigurationSnapshot
{
    internal static bool TryBindForUpdate<T>(T current, T incoming, bool compareParent = true) where T : TimeTickerEntity<T>
    {
        // Detached SDK clients know the ID they inserted. The store assigned the self-root ID.
        // Preserve that value on write and continue checking leases, generations and parentage.
        var rootId = incoming.ChainRootId;
        if (rootId == null && incoming.ParentId == null && current.ParentId == null && current.ChainRootId == current.Id)
            rootId = current.Id;
        var matches = current.Id == incoming.Id && (!compareParent || current.ParentId == incoming.ParentId) &&
           current.Status == incoming.Status && current.LockHolder == incoming.LockHolder &&
           current.LockedAt == incoming.LockedAt && current.LeaseUntil == incoming.LeaseUntil &&
           current.AcquisitionToken == incoming.AcquisitionToken && current.ExecutedAt == incoming.ExecutedAt &&
           current.ExceptionMessage == incoming.ExceptionMessage && current.SkippedReason == incoming.SkippedReason &&
           current.ElapsedTime == incoming.ElapsedTime && current.RetryCount == incoming.RetryCount &&
           current.ChainRootId == rootId && current.ChainGeneration == incoming.ChainGeneration &&
           current.StaleRestartCount == incoming.StaleRestartCount;
        if (matches) incoming.ChainRootId = rootId;
        return matches;
    }

    internal static bool TryFlatten<T>(IEnumerable<T> roots, out Dictionary<Guid, T> rows)
        where T : TimeTickerEntity<T>
    {
        rows = new Dictionary<Guid, T>();
        if (roots == null) return false;
        var pending = new Stack<T>(roots);
        while (pending.Count > 0)
        {
            var row = pending.Pop();
            if (row == null || row.Id == Guid.Empty || !rows.TryAdd(row.Id, row)) return false;
            var children = row.GetChildrenForRead();
            if (children == null) continue;
            foreach (var child in children)
            {
                if (child == null || child.ParentId != row.Id) return false;
                pending.Push(child);
            }
        }
        return true;
    }
}
