import assert from 'node:assert/strict';
import { randomUUID } from 'node:crypto';
import { TickerQSdk } from '../../hub/sdks/node/dist/index.js';

const [phase, timeId, cronId, occurrenceId] = process.argv.slice(2);
const worker = new TickerQSdk(options => options.connectToCore(process.env.TICKERQ_GRPC_URL)
  .setNodeName('order-producer').setApiKey(process.env.TICKERQ_NODE_KEY));
const store = worker.persistenceProvider;
const payload = name => Buffer.from(JSON.stringify({ name })).toString('base64');
const time = { id: timeId, function: 'NodeReport@node-demo', executionTime: new Date(Date.now() + 86400000).toISOString() };
const cron = { id: cronId, function: time.function, expression: '0 0 1 1 *', isEnabled: false };

try {
  if (phase === 'invalid-key') {
    await assert.rejects(worker.start(), { code: 16 }); // gRPC UNAUTHENTICATED
  } else if (phase === 'prepare') {
    await worker.start();
    time.request = cron.request = payload('first');
    assert.equal(await store.addTimeTickers([time]), 1);
    assert.equal(await store.insertCronTickers([cron]), 1);
    time.request = cron.request = payload('updated');
    assert.equal(await store.updateTimeTickers([time]), 1);
    assert.equal(await store.updateCronTickers([cron]), 1);
    const [updated, occurrence, missing] = await Promise.all([
      store.getTimeTickerRequest(timeId), store.getCronTickerOccurrenceRequest(occurrenceId),
      store.getTimeTickerRequest(randomUUID()),
    ]);
    assert.deepEqual(JSON.parse(updated.toString()), { name: 'updated' });
    assert.deepEqual(JSON.parse(occurrence.toString()), { name: 'occurrence override' });
    assert.equal(missing, null);
  } else if (phase === 'delete') {
    await worker.start();
    assert.equal(await store.removeTimeTickers([timeId, randomUUID()]), 1);
    assert.equal(await store.removeTimeTickers([timeId]), 0);
    assert.equal(await store.removeCronTickers([cronId, randomUUID()]), 1);
    assert.equal(await store.removeCronTickers([cronId]), 0);
  } else {
    throw Error('Unknown test phase');
  }
} finally {
  await worker.stop();
}
