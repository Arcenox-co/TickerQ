using System.Security.Cryptography;
using Microsoft.Extensions.DependencyInjection;
using TickerQ.Utilities;
using TickerQ.Utilities.Exceptions;
using TickerQ.Utilities.Models;

namespace TickerQ.RemoteExecutor.WorkerStream;

internal sealed class WorkerOutcomeUnknownException(string detail, Exception cause) : Exception(detail, cause);

internal static class WorkerRunDispatch
{
    // Children can share a scheduler acquisition token. Scope the idempotency key to the
    // individual job so two steps can safely write to the same downstream system.
    private static Guid RunId(Guid job, Guid acquisition)
    {
        Span<byte> input = stackalloc byte[32];
        job.TryWriteBytes(input[..16]);
        acquisition.TryWriteBytes(input[16..]);
        Span<byte> digest = stackalloc byte[32];
        SHA256.HashData(input, digest);
        digest[6] = (byte)((digest[6] & 0x0f) | 0x80);
        digest[8] = (byte)((digest[8] & 0x3f) | 0x80);
        return new Guid(digest[..16], bigEndian: true);
    }

    internal static TickerFunctionDelegate Track(TickerFunctionDelegate dispatch) => async (ct, services, context) =>
    {
        var journal = services.GetRequiredService<WorkerRunJournal>();
        context.RequestPayload ??= await services.GetRequiredService<IRemotePayloadLoader>().LoadPayloadAsync(context.Id, context.Type, ct);
        if (context.AcquisitionToken is Guid token) context.RunId = RunId(context.Id, token);
        var run = new WorkerRun(context.RunId, context.Id, context.FunctionName, context.RequestPayload,
            DateTime.UtcNow, "Running", null, context.Retries, context.RetryCount, ScheduledRetries: []);
        await journal.OpenAsync(context.Type, run, ct);
        string state = "Done";
        string? detail = null;
        try { await dispatch(ct, services, context); }
        catch (WorkerOutcomeUnknownException ex)
        {
            state = "OutcomeUnknown"; detail = ex.Message;
            throw new SdkOfflineSkipException($"Worker outcome unknown for run {run.RunId}. Reconcile before rerunning.");
        }
        catch (Exception ex)
        {
            state = ex switch
            {
                OperationCanceledException => "Cancelled",
                SdkOfflineSkipException or RemoteExecutionNotStartedException => "Skipped",
                _ => "Failed"
            };
            detail = ex.Message.Length > 2048 ? ex.Message[..2048] : ex.Message;
            throw;
        }
        finally
        {
            // Keep the dispatch fenced across a scheduler crash between the SDK reply and the
            // store's terminal update. Only the scheduler that completed that update closes the run.
            if (state == "OutcomeUnknown")
                await journal.FinishAsync(context.Type, run.JobId, run.RunId, state, context.RetryCount, detail, context.WorkerRetryCountReported);
            else
                context.WorkerRunCommitted = () => journal.FinishAsync(context.Type, run.JobId, run.RunId, state, context.RetryCount, detail, context.WorkerRetryCountReported);
        }
    };
}
