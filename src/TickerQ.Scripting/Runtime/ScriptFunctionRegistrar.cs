using Microsoft.Extensions.Logging;
using TickerQ.Utilities;
using TickerQ.Utilities.Base;
using TickerQ.Utilities.Enums;
using TickerQ.Utilities.Models;

namespace TickerQ.Scripting.Runtime;

/// <summary>
/// The one delegate registered for every script function. It looks the script up in the current image when the job
/// runs, so editing a script never republishes the registry and a job dispatched before a publish still runs the
/// version that is current when it executes.
/// </summary>
internal sealed class ScriptFunctionDispatcher(ScriptImageHolder holder, JintScriptRuntime runtime)
{
    public TickerFunctionDelegate Delegate => ExecuteAsync;

    private Task ExecuteAsync(CancellationToken cancellationToken, IServiceProvider serviceProvider, TickerFunctionContext context)
    {
        var name = context.FunctionName;
        if (!holder.Current.Scripts.TryGetValue(name, out var script))
            throw new ScriptExecutionException($"Script function '{name}' is not loaded on this node. It may have been deleted or not synchronized yet.");
        if (!script.Enabled)
            throw new ScriptExecutionException($"Script function '{name}' is disabled.");
        return runtime.RunAsync(script, context, serviceProvider, cancellationToken);
    }
}

/// <summary>Publishes an image's scripts as functions in the registry, replacing the previous script slice atomically.</summary>
internal sealed class ScriptFunctionRegistrar(ScriptingOptions options, ScriptFunctionDispatcher dispatcher, ILogger<ScriptFunctionRegistrar> logger)
{
    public bool IsScriptName(string name)
        => name != null && name.StartsWith(options.FunctionNamePrefix, StringComparison.Ordinal);

    /// <summary>
    /// Fails when a code-registered function uses the reserved prefix, because the registry merge would replace it.
    /// Called once before the first image is applied.
    /// </summary>
    public void EnsurePrefixIsFree()
    {
        var taken = TickerFunctionProvider.TickerFunctions.Keys.Where(IsScriptName).OrderBy(x => x, StringComparer.Ordinal).ToArray();
        if (taken.Length > 0)
            throw new InvalidOperationException(
                $"The function name prefix '{options.FunctionNamePrefix}' is reserved for dashboard scripts, but these functions use it: " +
                string.Join(", ", taken) + ". Rename them or choose another prefix in AddScripting.");
    }

    public void Apply(ScriptImage image)
    {
        var functions = new Dictionary<string, (string, TickerTaskPriority, TickerFunctionDelegate, int)>(StringComparer.Ordinal);
        var descriptors = new Dictionary<string, TickerFunctionDescriptor>(StringComparer.Ordinal);
        foreach (var script in image.Scripts.Values)
        {
            if (!IsScriptName(script.Name))
            {
                logger.LogError("Script {Name} does not use the prefix {Prefix} and was not registered.", script.Name, options.FunctionNamePrefix);
                continue;
            }
            functions[script.Name] = (null!, TickerTaskPriority.Normal, dispatcher.Delegate, Math.Max(0, script.Content.MaxConcurrency));
            descriptors[script.Name] = new TickerFunctionDescriptor(script.Name, TickerTaskPriority.Normal, null,
                TickerRequestContractConstants.InitialContractVersion, script.RequestContract, null);
        }

        TickerFunctionProvider.MergeRemoteSnapshot(functions, descriptors, IsScriptName);
    }
}
