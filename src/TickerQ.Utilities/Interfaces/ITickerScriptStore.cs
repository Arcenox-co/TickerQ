using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using TickerQ.Utilities.Scripting;

namespace TickerQ.Utilities.Interfaces;

/// <summary>
/// Optional operational-store capability that keeps dashboard-authored scripts and their libraries in a table of
/// their own (<c>TickerQScripts</c>). Every built-in provider implements it; a custom provider without it cannot
/// host the scripting package.
/// </summary>
public interface ITickerScriptStore
{
    /// <summary>False when the provider has this store but its table is not there yet.</summary>
    bool HasScriptTable => true;

    /// <summary>Every script and library row in this application namespace, oldest first.</summary>
    Task<IReadOnlyList<TickerScriptRow>> ListScriptRowsAsync(CancellationToken cancellationToken = default);

    Task<TickerScriptRow> GetScriptRowAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>Stores a new row at version 1. Throws <see cref="InvalidOperationException"/> when the id exists.</summary>
    Task<TickerScriptRow> CreateScriptRowAsync(TickerScriptRow row, CancellationToken cancellationToken = default);

    /// <summary>Replaces the row's state and name at <paramref name="expectedVersion"/>; null when that version is gone.</summary>
    Task<TickerScriptRow> UpdateScriptRowAsync(TickerScriptRow row, long expectedVersion, CancellationToken cancellationToken = default);

    /// <summary>Removes the row; false when it was not there.</summary>
    Task<bool> DeleteScriptRowAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>
    /// An opaque value that changes whenever any row in this namespace is created, updated, or deleted. Nodes poll
    /// it to learn that their script image is stale without loading every row.
    /// </summary>
    Task<string> GetScriptStoreStampAsync(CancellationToken cancellationToken = default);
}
