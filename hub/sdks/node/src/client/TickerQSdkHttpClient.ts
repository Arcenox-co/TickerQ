import * as https from 'node:https';
import * as http from 'node:http';
import { TickerSdkOptions, TICKERQ_SDK_CONSTANTS } from '../TickerSdkOptions';
import { generateSignature } from '../utils/TickerQSignature';

/**
 * HTTP client for communicating with TickerQ Hub and Scheduler.
 *
 * - Hub requests get X-Api-Key / X-Api-Secret headers.
 * - Scheduler requests get X-Timestamp / X-TickerQ-Signature headers.
 */
export class TickerQSdkHttpClient {
    private grpcTransport?: { request(method: string, path: string, body: unknown, signal?: AbortSignal): Promise<any> };
    useGrpcTransport(transport: NonNullable<TickerQSdkHttpClient['grpcTransport']>): void { this.grpcTransport = transport; }
    private readonly options: TickerSdkOptions;
    private readonly logger: TickerQLogger | null;
    private readonly insecureAgent: https.Agent | undefined;

    constructor(options: TickerSdkOptions, logger?: TickerQLogger) {
        this.options = options;
        this.logger = logger ?? null;

        if (options.allowSelfSignedCerts) {
            this.insecureAgent = new https.Agent({ rejectUnauthorized: false });
        }
    }

    async getAsync<TResponse>(path: string, signal?: AbortSignal): Promise<TResponse | null> {
        return this.sendAsync<undefined, TResponse>('GET', path, undefined, signal);
    }

    async postAsync<TRequest, TResponse>(path: string, request: TRequest, signal?: AbortSignal): Promise<TResponse | null> {
        return this.sendAsync<TRequest, TResponse>('POST', path, request, signal);
    }

    async putAsync<TRequest, TResponse>(path: string, request: TRequest, signal?: AbortSignal): Promise<TResponse | null> {
        return this.sendAsync<TRequest, TResponse>('PUT', path, request, signal);
    }

    /**
     * PUT that throws on failure instead of swallowing errors.
     * Used for critical operations like status reporting.
     */
    async putAsyncOrThrow<TRequest>(path: string, request: TRequest, signal?: AbortSignal): Promise<void> {
        if (this.grpcTransport) { await this.grpcTransport.request('PUT', path, request, signal); return; }
        const url = this.buildUrl(path);
        const body = JSON.stringify(request);
        const headers = this.buildHeaders(url, 'PUT', body);
        headers['Content-Type'] = 'application/json';

        await this.rawRequest(url, 'PUT', headers, body, signal);
    }

    async deleteAsync(path: string, signal?: AbortSignal): Promise<void> {
        await this.sendAsync<undefined, undefined>('DELETE', path, undefined, signal);
    }

    async getBytesAsync(path: string, signal?: AbortSignal): Promise<Buffer | null> {
        if (this.grpcTransport) return this.grpcTransport.request('GET', path, undefined, signal);
        const url = this.buildUrl(path);
        const headers = this.buildHeaders(url, 'GET', '');

        try {
            const response = await this.rawRequest(url, 'GET', headers, undefined, signal);
            return response.body;
        } catch (err) {
            this.logger?.error(`TickerQ HTTP GET ${path} error:`, err);
            return null;
        }
    }

    private async sendAsync<TRequest, TResponse>(
        method: string,
        path: string,
        request?: TRequest,
        signal?: AbortSignal,
    ): Promise<TResponse | null> {
        if (this.grpcTransport) return this.grpcTransport.request(method, path, request, signal);
        const url = this.buildUrl(path);
        const body = request !== undefined ? JSON.stringify(request) : '';
        const headers = this.buildHeaders(url, method, body);

        if (body) {
            headers['Content-Type'] = 'application/json';
        }

        try {
            const response = await this.rawRequest(url, method, headers, body || undefined, signal);
            if (response.body.length === 0) return null;
            return JSON.parse(response.body.toString('utf-8')) as TResponse;
        } catch (err) {
            this.logger?.error(`TickerQ HTTP ${method} ${path} error:`, err);
            return null;
        }
    }

    /**
     * Low-level HTTP request using node:http / node:https.
     * This bypasses fetch entirely so we can use https.Agent
     * with rejectUnauthorized: false for self-signed certs.
     */
    private rawRequest(
        url: URL,
        method: string,
        headers: Record<string, string>,
        body?: string,
        signal?: AbortSignal,
    ): Promise<{ statusCode: number; body: Buffer }> {
        return new Promise((resolve, reject) => {
            const isHttps = url.protocol === 'https:';
            const transport = isHttps ? https : http;

            const reqOptions: https.RequestOptions = {
                hostname: url.hostname,
                port: url.port || (isHttps ? 443 : 80),
                path: url.pathname + (url.search || ''),
                method,
                headers,
                timeout: this.options.timeoutMs,
            };

            // Apply insecure agent for self-signed certs
            if (isHttps && this.insecureAgent) {
                reqOptions.agent = this.insecureAgent;
            }

            const req = transport.request(reqOptions, (res) => {
                const chunks: Buffer[] = [];
                res.on('data', (chunk: Buffer) => chunks.push(chunk));
                res.on('end', () => {
                    const responseBody = Buffer.concat(chunks);

                    if (!res.statusCode || res.statusCode < 200 || res.statusCode >= 300) {
                        const errMsg = `TickerQ HTTP ${method} ${url.pathname} failed: ${res.statusCode} ${responseBody.toString('utf-8')}`;
                        this.logger?.error(errMsg);
                        reject(new Error(errMsg));
                        return;
                    }

                    resolve({ statusCode: res.statusCode, body: responseBody });
                });
            });

            req.on('error', reject);
            req.on('timeout', () => {
                req.destroy(new Error(`TickerQ HTTP ${method} ${url.pathname} timed out after ${this.options.timeoutMs}ms`));
            });

            // Abort support
            if (signal) {
                if (signal.aborted) {
                    req.destroy(new Error('Aborted'));
                    return;
                }
                signal.addEventListener('abort', () => req.destroy(new Error('Aborted')), { once: true });
            }

            if (body) {
                req.write(body, 'utf-8');
            }
            req.end();
        });
    }

    private buildUrl(path: string): URL {
        if (this.isHubPath(path)) {
            return new URL(path, this.options.hubUri);
        }

        const schedulerBase = new URL(this.options.apiUri ?? this.options.hubUri);
        schedulerBase.pathname = `${schedulerBase.pathname.replace(/\/+$/, '')}/`;
        schedulerBase.search = '';
        schedulerBase.hash = '';
        // Scheduler paths are relative to the explicitly configured compatibility prefix.
        // A leading slash would otherwise discard `/tickerq/node/` under WHATWG URL rules.
        return new URL(path.replace(/^\/+/, ''), schedulerBase);
    }

    private isHubPath(path: string): boolean {
        return path.startsWith('/api/apps/');
    }

    private isHubRequest(url: URL): boolean {
        return url.hostname === TICKERQ_SDK_CONSTANTS.HubHostname;
    }

    private buildHeaders(url: URL, method: string, body: string): Record<string, string> {
        const headers: Record<string, string> = {};

        if (this.isHubRequest(url)) {
            if (this.options.apiKey) headers['X-Api-Key'] = this.options.apiKey;
            if (this.options.apiSecret) headers['X-Api-Secret'] = this.options.apiSecret;
        } else if (this.options.webhookSignature) {
            const timestamp = Math.floor(Date.now() / 1000);
            const pathAndQuery = url.pathname + (url.search || '');
            const signature = generateSignature(
                this.options.webhookSignature,
                method,
                pathAndQuery,
                timestamp,
                body,
            );
            headers['X-Timestamp'] = String(timestamp);
            headers['X-TickerQ-Signature'] = signature;
        }

        return headers;
    }
}

export interface TickerQLogger {
    info(message: string, ...args: unknown[]): void;
    warn(message: string, ...args: unknown[]): void;
    error(message: string, ...args: unknown[]): void;
}
