import assert from 'node:assert/strict';
import * as grpc from '@grpc/grpc-js';
import { loadSync } from '@grpc/proto-loader';
import { channel } from 'node:diagnostics_channel';
import { randomUUID, createHmac } from 'node:crypto';
import { setTimeout as delay } from 'node:timers/promises';
import { TickerQSdk } from '../dist/TickerQSdk.js';
import { generateSignature } from '../dist/utils/TickerQSignature.js';
import { TickerStatus } from '../dist/enums/TickerStatus.js';

const proto = grpc.loadPackageDefinition(loadSync(new URL('../protos/worker_service.proto', import.meta.url).pathname,
  { longs: String, enums: Number, bytes: Buffer, defaults: false, oneofs: true }));
const secret = 'grpc-execution-test-secret';
const server = new grpc.Server();
let stream, manifest, registrations = 0, executions = 0;
const replies = new Map();
const logs = [];
let retainedLogger;
let heartbeat;
server.addService(proto.tickerq.worker.v1.SchedulerWorkerService.service, { openWorkerStream(call) {
  stream = call;
  call.on('error', () => {});
  call.on('data', frame => {
    if (frame.nodeHello) {
      assert.equal(frame.nodeHello.apiKey, 'test-key');
      assert.equal(frame.nodeHello.runtimeVersion, process.versions.node);
      manifest = JSON.parse(frame.nodeHello.manifestJson.toString());
      registrations++;
      call.write({ helloAck: { workerId: randomUUID(), nodeSecret: secret } });
    } else if (frame.heartbeat) heartbeat = frame.heartbeat;
    else if (frame.logLine) logs.push(frame.logLine);
    else if (frame.nodeReply) replies.get(frame.nodeReply.requestId)?.(frame.nodeReply);
    else if (frame.addTimeTickers) {
      assert.equal(JSON.parse(frame.addTimeTickers.entitiesJson.toString())[0].function, 'GrpcJob');
      call.write({ operationResult: { requestId: frame.addTimeTickers.requestId, success: true, affected: 1 } });
    }
  });
} });
const port = await new Promise((resolve, reject) => server.bindAsync('127.0.0.1:0', grpc.ServerCredentials.createInsecure(), (error, port) => error ? reject(error) : resolve(port)));
const sdk = new TickerQSdk(o => o.connectToCore(`http://127.0.0.1:${port}`).setApiKey('test-key').setNodeName('grpc-test'));
sdk.registerFunction('GrpcJob', async context => {
  executions++;
  await delay(2);
  context.logger.warn('Handling %s', context.id);
  // Simulate the native diagnostic independently of the Node version running CI.
  channel('console.info').publish(['Console message for %s', context.id]);
  retainedLogger = context.logger;
  context.setResult({ greeting: 'from-node' });
});
sdk.registerFunction('GrpcSlow', async (_context, signal) => { await delay(60_000, undefined, { signal }); });

function identity() { return { tickerType: 0, tickerId: randomUUID(), acquisitionToken: randomUUID(), dispatchId: randomUUID(), nodeEpoch: manifest.nodeEpoch }; }
function body(id, functionName) { return { ...id, id: id.tickerId, type: 0, executionId: id.dispatchId, functionName, retryCount: 0, isDue: false, scheduledFor: new Date().toISOString(), hasRequest: false, requestPayload: null }; }
async function send(kind, value) {
  const requestId = randomUUID(), nonce = randomUUID(), path = `/grpc-test/${kind}`;
  const bytes = Buffer.from(JSON.stringify(value)), timestamp = Math.floor(Date.now() / 1000);
  const result = new Promise(resolve => replies.set(requestId, resolve));
  stream.write({ nodeCall: { requestId, path, body: bytes, headers: {
    'x-timestamp': String(timestamp), 'x-request-nonce': nonce,
    'x-tickerq-signature': generateSignature(secret, 'POST', path, timestamp, bytes, nonce),
  } } });
  try {
    const reply = await result;
    const expected = createHmac('sha256', secret).update(Buffer.concat([
      Buffer.from(`${reply.status}\n${path}\n${reply.headers['x-response-timestamp']}\n${nonce}\n`), reply.body,
    ])).digest('base64');
    assert.equal(reply.headers['x-tickerq-signature'], expected);
    return { status: reply.status, body: JSON.parse(reply.body.toString()) };
  } finally { replies.delete(requestId); }
}
const deadline = setTimeout(() => { console.error('gRPC test timed out'); process.exit(1); }, 15_000);
try {
  await sdk.start();
  assert.equal(manifest.nodeName, 'grpc-test');
  assert.deepEqual(manifest.functions.map(f => f.functionName).sort(), ['GrpcJob', 'GrpcSlow']);
  const id = identity(), execute = body(id, 'GrpcJob');
  const success = await send('execute', execute);
  assert.equal(success.status, 200);
  assert.equal(heartbeat.activeJobs, 0);
  assert.equal(heartbeat.queuedJobs, 0);
  assert.equal(success.body.status, TickerStatus.Done);
  assert.equal(JSON.parse(Buffer.from(success.body.resultEnvelope.payload, 'base64').toString()).greeting, 'from-node');
  retainedLogger.error('late');
  channel('console.info').publish(['outside execution']);
  await send('execute', execute);
  assert.equal(executions, 1, 'duplicate dispatch must return the retained result');
  assert.equal((await send('finalize', { ...id, controlNonce: randomUUID() })).status, 200);
  const peers = [identity(), identity()];
  await Promise.all(peers.map(peer => send('execute', body(peer, 'GrpcJob'))));
  assert.equal(logs.length, 6, 'only log active executions once even across replay');
  for (const run of [id, ...peers]) {
    const lines = logs.filter(line => line.dispatchId === run.dispatchId);
    assert.deepEqual(lines.map(line => [line.level, line.message]), [
      [3, 'Handling ' + run.tickerId], [2, 'Console message for ' + run.tickerId],
    ]);
    assert.ok(lines.every(line => line.tickerId === run.tickerId));
  }
  const slow = identity();
  const running = send('execute', body(slow, 'GrpcSlow'));
  const cancelled = await send('cancel', { ...slow, controlNonce: randomUUID() });
  assert.equal(cancelled.status, 200);
  assert.equal((await running).body.status, TickerStatus.Cancelled);
  assert.equal(await sdk.persistenceProvider.addTimeTickers([{ function: 'GrpcJob' }]), 1);
  stream.end();
  while (registrations < 2) await delay(20);
  assert.equal(manifest.nodeEpoch, sdk.options.nodeEpoch, 'reconnect keeps execution identity stable');
  console.log('direct Node gRPC: registration, signed outcomes, replay, cancellation, CRUD and reconnect passed');
} finally {
  clearTimeout(deadline);
  await sdk.stop();
  server.forceShutdown();
}
