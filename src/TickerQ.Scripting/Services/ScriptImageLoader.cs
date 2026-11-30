using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TickerQ.Scripting.Runtime;
using TickerQ.Utilities.Interfaces;

namespace TickerQ.Scripting.Services;

/// <summary>Reads the store, builds the image, registers its functions and makes it current, one reload at a time.</summary>
internal sealed class ScriptImageLoader(
    ITickerScriptStore store,
    ScriptImageBuilder builder,
    ScriptFunctionRegistrar registrar,
    ScriptImageHolder holder,
    ITickerQNotificationHubSender hub,
    ILogger<ScriptImageLoader> logger)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _prefixChecked;

    public async Task<ScriptImage> ReloadAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!_prefixChecked)
            {
                registrar.EnsurePrefixIsFree();
                _prefixChecked = true;
            }

            var rows = await store.ListScriptRowsAsync(cancellationToken).ConfigureAwait(false);
            var image = builder.Build(rows);
            var previous = holder.Current;
            registrar.Apply(image);
            holder.Current = image;

            if (!string.Equals(previous.Hash, image.Hash, StringComparison.Ordinal))
            {
                logger.LogInformation("Script image rebuilt: {Scripts} script(s), {Libraries} library(ies).",
                    image.Scripts.Count, image.Libraries.Count);
                await hub.ScriptsChangedAsync().ConfigureAwait(false);
            }
            return image;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Reloads when the store's stamp differs from the current image's; true when it reloaded.</summary>
    public async Task<bool> ReloadIfChangedAsync(CancellationToken cancellationToken = default)
    {
        var stamp = await store.GetScriptStoreStampAsync(cancellationToken).ConfigureAwait(false);
        if (string.Equals(stamp, holder.Current.Stamp, StringComparison.Ordinal))
            return false;
        await ReloadAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }
}

/// <summary>
/// Loads the image at startup, after reconciliation and before the scheduler polls, then keeps it in step with the
/// store by polling its stamp. Runs on scheduler and queue-only hosts alike, because both validate function names.
/// </summary>
internal sealed class ScriptStoreSynchronizer(
    ScriptImageLoader loader,
    ITickerScriptStore store,
    ScriptingOptions options,
    ILogger<ScriptStoreSynchronizer> logger) : IHostedService
{
    private readonly CancellationTokenSource _stopping = new();
    private Task? _loop;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (!store.HasScriptTable)
            throw new InvalidOperationException(
                "The operational store has no TickerQScripts table. Generate and apply a migration for the current " +
                "TickerQ schema before enabling scripting.");

        try
        {
            await loader.ReloadAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not InvalidOperationException)
        {
            throw new InvalidOperationException(
                "TickerQ could not load dashboard scripts from the operational store. If the store was just upgraded, " +
                "apply the migration that adds the TickerQScripts table.", ex);
        }

        _loop = Task.Run(() => LoopAsync(_stopping.Token), CancellationToken.None);
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _stopping.Cancel();
        if (_loop != null)
        {
            try
            {
                await _loop.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }
    }

    private async Task LoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(options.SyncInterval, token).ConfigureAwait(false);
                await loader.ReloadIfChangedAsync(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Checking the script store for changes failed; retrying in {Interval}.", options.SyncInterval);
            }
        }
    }
}
