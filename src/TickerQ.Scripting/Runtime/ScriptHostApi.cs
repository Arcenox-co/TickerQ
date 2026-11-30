namespace TickerQ.Scripting.Runtime;

/// <summary>The JavaScript side of the host API: builds the frozen <c>ctx</c> object from the host functions.</summary>
internal static class ScriptHostApi
{
    public const string EntryPoint = "run";

    /// <summary>
    /// Runs before any library. UMD builds look for the global object as <c>self</c>, <c>global</c> or, failing
    /// those, <c>Function('return this')()</c>; string compilation is off, so the aliases let them load.
    /// </summary>
    public const string LibraryBootstrap = """
        var global = globalThis;
        var self = globalThis;
        """;

    /// <summary>Runs after the libraries and before the script. Expects the <c>__tq_*</c> host values to be set.</summary>
    public const string Prelude = """
        (function () {
          const request = __tq_request === null ? null : JSON.parse(__tq_request);
          const hasParentResult = __tq_parentResult !== null;
          const parentResult = hasParentResult ? JSON.parse(__tq_parentResult) : undefined;
          const format = (args) => args.map((a) => {
            if (typeof a === 'string') return a;
            if (a instanceof Error) {
              const head = (a.name || 'Error') + ': ' + (a.message || '');
              return a.stack ? head + '\n' + a.stack : head;
            }
            if (a === undefined) return 'undefined';
            try { return JSON.stringify(a); } catch { return String(a); }
          }).join(' ');
          const log = Object.freeze({
            debug: (...a) => __tq_log('debug', format(a)),
            info: (...a) => __tq_log('info', format(a)),
            warn: (...a) => __tq_log('warn', format(a)),
            error: (...a) => __tq_log('error', format(a)),
          });
          const http = __tq_httpEnabled ? Object.freeze({
            fetch(url, init) {
              const i = init || {};
              const body = i.body == null ? null : (typeof i.body === 'string' ? i.body : JSON.stringify(i.body));
              const r = JSON.parse(__tq_http(i.method || 'GET', String(url), body, i.headers ? JSON.stringify(i.headers) : null));
              return Object.freeze({
                status: r.status,
                ok: r.status >= 200 && r.status < 300,
                headers: r.headers,
                text() { return r.body; },
                json() { return JSON.parse(r.body); },
              });
            },
          }) : undefined;
          globalThis.__tq_ctx = Object.freeze({
            request,
            hasParentResult,
            parentResult,
            id: __tq_id,
            functionName: __tq_functionName,
            scheduledFor: __tq_scheduledFor,
            retryCount: __tq_retryCount,
            isTestRun: __tq_isTestRun,
            log,
            http,
            progress(percent, message) { __tq_progress(Number(percent), message == null ? null : String(message)); },
            setResult(value) { __tq_setResult(value === undefined ? 'null' : JSON.stringify(value)); },
            get cancelled() { return __tq_cancelled(); },
            throwIfCancelled() { if (__tq_cancelled()) throw new Error('Cancellation was requested.'); },
          });
          globalThis.console = Object.freeze({ log: log.info, info: log.info, warn: log.warn, error: log.error, debug: log.debug });
        })();
        """;

    /// <summary>TypeScript declarations of the host API, shown by the dashboard editor.</summary>
    public const string Typings = """
        /** The object passed to run(ctx). */
        interface TickerQScriptContext {
          /** The job's request payload, parsed from JSON; null when the job has none. */
          readonly request: any;
          /** Whether the direct parent in a chain published a result. */
          readonly hasParentResult: boolean;
          /** The direct parent's published result, parsed from JSON; undefined when there is none. */
          readonly parentResult: any;
          /** The execution id. */
          readonly id: string;
          readonly functionName: string;
          /** When the job was scheduled to run, as an ISO-8601 UTC string. */
          readonly scheduledFor: string;
          /** 0 on the first attempt. */
          readonly retryCount: number;
          /** True for a dashboard test run; side effects still happen. */
          readonly isTestRun: boolean;
          /** Writes to the execution log; objects are JSON-encoded. console.* maps here too. */
          readonly log: {
            debug(...args: unknown[]): void;
            info(...args: unknown[]): void;
            warn(...args: unknown[]): void;
            error(...args: unknown[]): void;
          };
          /** HTTP to allow-listed hosts; undefined when no host is allowed. */
          readonly http?: {
            fetch(url: string, init?: { method?: string; headers?: Record<string, string>; body?: unknown }): {
              readonly status: number;
              readonly ok: boolean;
              readonly headers: Record<string, string>;
              text(): string;
              json(): any;
            };
          };
          /** Reports progress, 0 to 100, with an optional message of up to 500 characters. */
          progress(percent: number, message?: string): void;
          /** Publishes the job's result, which the next chain step can read. The last value wins; TickerQ logs it once at the end of a successful run. */
          setResult(value: unknown): void;
          /** True once cancellation or a timeout was requested. */
          readonly cancelled: boolean;
          throwIfCancelled(): void;
        }

        /** Define this at the top level. It may be async. */
        declare function run(ctx: TickerQScriptContext): void | Promise<void>;
        """;

    public const string Template = """
        // A TickerQ script function. `run` is called once per execution.
        async function run(ctx) {
          ctx.log.info(`Running ${ctx.functionName} for job ${ctx.id}`);
          const request = ctx.request;

          // Your work here. Report progress for long loops and publish a result for the next chain step.
          ctx.progress(100, 'Done');
          ctx.setResult({ ok: true });
        }
        """;
}
