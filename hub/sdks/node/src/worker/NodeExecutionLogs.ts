import { AsyncLocalStorage } from 'node:async_hooks';
import { channel } from 'node:diagnostics_channel';
import { formatWithOptions } from 'node:util';
import type { RemoteExecutionContext } from '../models/RemoteExecutionContext';

const levels = { debug: 1, log: 2, info: 2, warn: 3, error: 4 } as const;
type Method = keyof typeof levels;
export type ExecutionLogger = Pick<Console, Method>;
export type ExecutionLogFrame = { dispatchId: string; tickerId: string; tickerType: number; level: number; message: string };
type Write = (method: Method, args: unknown[]) => void;

/** Capture console diagnostics only on the async flow of a live handler. */
export class NodeExecutionLogs {
    private readonly current = new AsyncLocalStorage<{ write?: Write }>();
    private readonly unsubscribe: (() => void)[] = [];

    constructor(private readonly send: (frame: ExecutionLogFrame) => void) {
        for (const method of Object.keys(levels) as Method[]) {
            const diagnostic = channel('console.' + method);
            const listener = (args: unknown) => {
                if (Array.isArray(args)) this.current.getStore()?.write?.(method, args);
            };
            diagnostic.subscribe(listener);
            this.unsubscribe.push(() => diagnostic.unsubscribe(listener));
        }
    }

    async run(context: RemoteExecutionContext, invoke: (logger: ExecutionLogger) => Promise<void>): Promise<void> {
        const scope = { write: undefined as Write | undefined };
        scope.write = (method, args) => {
            try {
                const text = formatWithOptions({ colors: false, customInspect: false, getters: false, maxStringLength: 16384 }, ...args);
                // Bound each frame before serialization. Core applies its configured UTF-8 limits.
                const message = text.length > 16384 ? text.slice(0, 16383) + '…' : text;
                this.send({ dispatchId: context.executionId, tickerId: context.id,
                    tickerType: context.type, level: levels[method], message });
            } catch { /* Diagnostic formatting and transport must never fail a job. */ }
        };
        const log = (method: Method) => (...args: unknown[]) => scope.write?.(method, args);
        const logger: ExecutionLogger = { debug: log('debug'), log: log('log'), info: log('info'), warn: log('warn'), error: log('error') };
        try {
            await this.current.run(scope, invoke, logger);
        } finally {
            // A detached timer or retained logger must not keep writing to a completed attempt.
            scope.write = undefined;
        }
    }

    stop(): void {
        for (const unsubscribe of this.unsubscribe.splice(0)) unsubscribe();
        this.current.disable();
    }
}
