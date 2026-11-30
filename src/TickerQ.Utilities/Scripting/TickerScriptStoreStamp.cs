using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;

namespace TickerQ.Utilities.Scripting;

/// <summary>
/// Computes the store stamp every provider returns from <c>GetScriptStoreStampAsync</c>: a hash over each row's id,
/// version and last write, in id order, so a create, update or delete anywhere in the namespace changes it.
/// </summary>
public static class TickerScriptStoreStamp
{
    public static string Compute(IEnumerable<(Guid Id, long Version, DateTime UpdatedAtUtc)> heads)
    {
        ArgumentNullException.ThrowIfNull(heads);
        var ordered = new List<(Guid Id, long Version, DateTime UpdatedAtUtc)>(heads);
        ordered.Sort((a, b) => a.Id.CompareTo(b.Id));
        if (ordered.Count == 0)
            return "empty";

        var builder = new StringBuilder(ordered.Count * 64);
        foreach (var (id, version, updatedAt) in ordered)
            builder.Append(id.ToString("N")).Append(':').Append(version).Append(':').Append(updatedAt.Ticks).Append('\n');
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString()));
        return ordered.Count + ":" + Convert.ToHexString(hash.AsSpan(0, 12)).ToLowerInvariant();
    }
}
