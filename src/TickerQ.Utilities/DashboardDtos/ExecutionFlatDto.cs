using System;
using TickerQ.Utilities.Enums;

namespace TickerQ.Utilities.DashboardDtos
{
    public enum ExecutionType
    {
        TimeTicker = 0,
        CronOccurrence = 1
    }

    public class ExecutionFlatDto
    {
        public Guid Id { get; set; }
        public ExecutionType Type { get; set; }

        /// <summary>
        /// Parent cron ticker id for cron occurrences — lets the dashboard's
        /// "retry" action re-run the schedule on demand without an extra
        /// lookup. Null for time-ticker executions.
        /// </summary>
        public Guid? CronTickerId { get; set; }
        public Guid? ChainRootId { get; set; }
        public ChainExecutionSummaryDto ChainSummary { get; set; }

        /// <summary>Distinct worker-qualified functions from the chain, including nested steps.</summary>
        public string[] ChainWorkerFunctions { get; set; }
        public string FunctionName { get; set; }
        public TickerStatus Status { get; set; }
        public DateTime ScheduledFor { get; set; }
        public long ElapsedTime { get; set; }
        public double? ProgressPercent { get; set; }
        public string ProgressMessage { get; set; }
        public DateTime? ProgressUpdatedAt { get; set; }
        public int RetryCount { get; set; }
        /// <summary>
        /// Max retries configured on the parent ticker / cron. The dashboard
        /// renders Retries as "RetryCount/Retries" — without the max we can
        /// only show the count, which loses the "out of how many" framing the
        /// time-ticker / cron-detail tables already provide.
        /// </summary>
        public int Retries { get; set; }
        public string ExceptionMessage { get; set; }
        /// <summary>
        /// Reason the run was Skipped (e.g. "SDK offline"). Persisted on the
        /// row separate from <see cref="ExceptionMessage"/> because the
        /// scheduler routes Skip details there. Surfaces in the dashboard's
        /// log panel as a synthetic fallback line when the run produced no
        /// captured logs (common for skip-before-dispatch cases).
        /// </summary>
        public string SkippedReason { get; set; }
        public DateTime? ExecutedAt { get; set; }
        /// <summary>
        /// For time tickers: the number of direct chain children. Lets the
        /// executions table render a chain icon next to root rows so the user
        /// can spot which executions kicked off a workflow vs ran standalone.
        /// For cron triggers, use ChainRootId to inspect the separately tracked chain.
        /// </summary>
        public int ChildCount { get; set; }
        /// <summary>The instance/replica that claimed/ran this execution (entity's LockHolder). Null until claimed.</summary>
        public string LockHolder { get; set; }
        /// <summary>When the execution was claimed (LockHolder set). Null until claimed.</summary>
        public DateTime? LockedAt { get; set; }
    }
}
