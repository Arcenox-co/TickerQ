import type { TickerQTaskScheduler } from './TickerQTaskScheduler';
import { NodeExecutionLogs } from './NodeExecutionLogs';
import * as grpc from '@grpc/grpc-js';
import { loadSync } from '@grpc/proto-loader';
import { join } from 'node:path';
import { randomUUID } from 'node:crypto';
import type { TickerSdkOptions } from '../TickerSdkOptions';
import type { TickerQFunctionSyncService } from '../infrastructure/TickerQFunctionSyncService';
import type { SdkExecutionEndpoint } from '../middleware/SdkExecutionEndpoint';
import type { TickerQLogger } from '../client/TickerQSdkHttpClient';

type Frame = Record<string, any>;
type Pending = { resolve: (value: any) => void; reject: (reason: Error) => void; cleanup: () => void };

/** One outbound connection carries registration, execution, cancellation and SDK job operations. */
export class NodeGrpcClient {
    private client: grpc.Client;
    private stream: grpc.ClientDuplexStream<Frame, Frame> | null = null;
    private ready = false;
    private stopped = false;
    private reconnect?: NodeJS.Timeout;
    private heartbeat?: NodeJS.Timeout;
    private backoff = 1000;
    private pending = new Map<string, Pending>();
    private initialResolve?: () => void;
    private initialReject?: (reason: Error) => void;

    constructor(private options: TickerSdkOptions, private sync: TickerQFunctionSyncService,
        private endpoint: SdkExecutionEndpoint, private scheduler: TickerQTaskScheduler, private logger?: TickerQLogger) {
        const definition = loadSync(join(__dirname, '../../protos/worker_service.proto'), {
            longs: String, enums: Number, bytes: Buffer, defaults: false, oneofs: true,
        });
        const proto = grpc.loadPackageDefinition(definition) as any;
        const uri = new URL(options.coreGrpcUri!);
        this.client = new proto.tickerq.worker.v1.SchedulerWorkerService(uri.host,
            uri.protocol === 'https:' ? grpc.credentials.createSsl() : grpc.credentials.createInsecure(),
            { 'grpc.max_receive_message_length': 4 * 1024 * 1024, 'grpc.max_send_message_length': 4 * 1024 * 1024 });
    }

    async start(): Promise<void> {
        const ready = new Promise<void>((resolve, reject) => {
            this.initialResolve = resolve;
            this.initialReject = reject;
        });
        this.endpoint.retryScheduled = (dispatchId, attempt, delaySeconds) => {
            if (this.ready && this.stream?.writable)
                this.stream.write({ retryScheduled: { dispatchId, attempt, delaySeconds } });
        };
        this.endpoint.executionLogs = new NodeExecutionLogs(frame => {
            const stream = this.stream;
            if (this.ready && stream?.writable && !stream.destroyed && !stream.writableNeedDrain)
                stream.write({ logLine: frame });
        });
        let timeout: NodeJS.Timeout | undefined;
        try {
            this.connect();
            await Promise.race([ready, new Promise<never>((_, reject) => {
                timeout = setTimeout(() => reject(new Error('Core gRPC registration timed out. Check the endpoint, credential and Core logs.')), 30_000);
            })]);
        } catch (error) { this.stop(); throw error; }
        finally {
            clearTimeout(timeout);
            this.initialResolve = undefined;
            this.initialReject = undefined;
        }
    }

    private connect(): void {
        if (this.stopped) return;
        const stream = (this.client as any).openWorkerStream() as grpc.ClientDuplexStream<Frame, Frame>;
        this.stream = stream;
        stream.on('data', (frame: Frame) => {
            if (this.stream !== stream) return;
            if (frame.helloAck) {
                if (!frame.helloAck.nodeSecret) { stream.cancel(); return; }
                this.options.webhookSignature = frame.helloAck.nodeSecret;
                this.ready = true; this.backoff = 1000;
                this.initialResolve?.(); this.initialResolve = undefined;
                this.logger?.info('TickerQ Node worker connected to Core over gRPC.');
                const reportActivity = () => stream.write({ heartbeat: {
                    unixMs: String(Date.now()), activeJobs: this.scheduler.totalActiveWorkers,
                    queuedJobs: this.scheduler.totalQueuedTasks,
                } });
                reportActivity();
                this.heartbeat = setInterval(reportActivity, 5_000);
                this.heartbeat.unref();
            } else if (frame.nodeCall) {
                // Execute and cancellation frames must run independently so cancellation is never
                // queued behind the execution it needs to interrupt.
                void this.endpoint.handleGrpc(frame.nodeCall).then(reply => {
                    if (this.stream === stream) stream.write({ nodeReply: { requestId: frame.nodeCall.requestId, ...reply } });
                }).catch(() => { if (this.stream === stream) stream.cancel(); });
            } else if (frame.operationResult || frame.bytesResult) {
                const result = frame.operationResult ?? frame.bytesResult;
                const pending = this.pending.get(result.requestId);
                if (!pending) return;
                this.pending.delete(result.requestId); pending.cleanup();
                if (!result.success) pending.reject(new Error(result.error || 'Core operation failed.'));
                else pending.resolve(frame.bytesResult ? (result.found ? result.payload ?? Buffer.alloc(0) : null) : result.affected ?? 0);
            }
        });
        const disconnected = () => {
            if (this.stream !== stream) return;
            this.ready = false; this.stream = null; clearInterval(this.heartbeat);
            for (const pending of this.pending.values()) { pending.cleanup(); pending.reject(new Error('Core gRPC connection closed.')); }
            this.pending.clear();
            if (!this.stopped) {
                this.reconnect = setTimeout(() => this.connect(), this.backoff);
                this.backoff = Math.min(30_000, this.backoff * 2);
            }
        };
        stream.on('error', (error: grpc.ServiceError) => {
            if (this.stream !== stream || this.stopped) return;
            if (!this.ready && this.initialReject && [
                grpc.status.UNAUTHENTICATED, grpc.status.PERMISSION_DENIED, grpc.status.INVALID_ARGUMENT,
                grpc.status.FAILED_PRECONDITION, grpc.status.UNIMPLEMENTED,
            ].includes(error.code)) {
                this.initialReject(error);
                return;
            }
            this.logger?.warn(`TickerQ Core gRPC connection failed (status ${error.code}); reconnecting.`);
            disconnected();
        });
        stream.on('end', disconnected); stream.on('close', disconnected);
        const manifest = Buffer.from(JSON.stringify(this.sync.buildManifest()));
        if (manifest.length > 2 * 1024 * 1024) { this.stop(); throw new Error('Worker manifest exceeds 2 MiB.'); }
        stream.write({ nodeHello: { apiKey: this.options.apiKey, manifestJson: manifest, runtimeVersion: process.versions.node } });
    }

    stop(): void {
        this.stopped = true; clearTimeout(this.reconnect); clearInterval(this.heartbeat);
        this.endpoint.executionLogs?.stop();
        this.endpoint.executionLogs = undefined;
        this.stream?.cancel(); this.client.close();
    }

    async request(method: string, path: string, body: unknown, signal?: AbortSignal): Promise<any> {
        if (!this.ready || !this.stream) throw new Error('Core gRPC worker is not connected.');
        if (signal?.aborted) throw new Error('Operation aborted.');
        if (this.pending.size >= 1024) throw new Error('Too many pending Core operations.');
        const requestId = randomUUID();
        const key = `${method} ${path}`;
        const operations: Record<string, string> = {
            'POST /time-tickers': 'addTimeTickers', 'PUT /time-tickers': 'updateTimeTickers',
            'POST /cron-tickers': 'insertCronTickers', 'PUT /cron-tickers': 'updateCronTickers',
            'POST /time-tickers/delete': 'removeTimeTickers', 'POST /cron-tickers/delete': 'removeCronTickers',
        };
        let operation = operations[key];
        let payload: Frame = { requestId };
        if (operation) {
            if (path.endsWith('/delete')) payload.ids = body;
            else payload.entitiesJson = Buffer.from(JSON.stringify(body));
        } else if (method === 'GET' && /^\/(time-tickers|cron-ticker-occurrences)\/request\/[0-9a-f-]+$/i.test(path)) {
            operation = path.startsWith('/time-tickers/') ? 'getTimeTickerRequest' : 'getCronOccurrenceRequest';
            payload.tickerId = path.split('/').pop();
        } else {
            // Node execution status/results are finalized by Core using fenced outcomes. The
            // legacy status RPC lacks acquisition fencing, so never silently drop that proof.
            throw new Error(`This operation is not supported by the direct gRPC worker: ${key}. Core owns execution finalization.`);
        }
        return new Promise((resolve, reject) => {
            const abort = () => { this.pending.delete(requestId); cleanup(); reject(new Error('Operation aborted.')); };
            const timer = setTimeout(() => { this.pending.delete(requestId); cleanup(); reject(new Error('Core operation timed out.')); }, this.options.timeoutMs);
            const cleanup = () => { clearTimeout(timer); signal?.removeEventListener('abort', abort); };
            this.pending.set(requestId, { resolve, reject, cleanup });
            signal?.addEventListener('abort', abort, { once: true });
            this.stream!.write({ [operation]: payload });
        });
    }
}
