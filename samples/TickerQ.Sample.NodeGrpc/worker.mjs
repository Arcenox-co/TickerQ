import { TickerQSdk } from '../../hub/sdks/node/dist/index.js';
import { setTimeout as delay } from 'node:timers/promises';

if (!process.env.TICKERQ_NODE_KEY) throw new Error('Set TICKERQ_NODE_KEY to the Core worker key.');
const sdk = new TickerQSdk(options => options
  .connectToCore(process.env.TICKERQ_GRPC_URL ?? 'http://localhost:5341')
  .setApiKey(process.env.TICKERQ_NODE_KEY)
  .setNodeName('node-demo'), console);

sdk.registerFunction('NodeHello', async context => {
  context.logger.info('Hello from the Node worker');
});
sdk.registerFunction('NodeSlow', async (context, signal) => {
  context.logger.info('Waiting for 30 seconds');
  await delay(30_000, undefined, { signal });
  context.logger.info('Wait completed');
});
sdk.registerFunction('NodeFails', async context => {
  context.logger.warn('Triggering the sample failure');
  throw new Error('Intentional Node demo failure');
});
sdk.function('NodeReport')
  .withRequest({ name: 'TickerQ' }, { schema: {
    type: 'object', properties: { name: { type: 'string' } }, required: ['name'], additionalProperties: false,
  } })
  .withResult({ message: '' }, { schema: {
    type: 'object', properties: { message: { type: 'string' } }, required: ['message'], additionalProperties: false,
  } })
  .handle(async context => {
    context.logger.info('Preparing the greeting');
    context.setResult({ message: `Hello ${context.request.name} from Node` });
  });

await sdk.start();
console.log('Node worker ready. Schedule NodeHello@node-demo in the Core dashboard.');
for (const event of ['SIGINT', 'SIGTERM']) process.once(event, async () => {
  await sdk.stop();
  process.exit(0);
});
