// Sends a payment reminder for an unpaid order through an HTTP API.
// The sample allows ctx.http.fetch to httpbin.org, which echoes the request back, so you can see what was sent.
async function run(ctx) {
  const { orderId, customerEmail, amountDue, currency = 'EUR', dryRun = false } = ctx.request;
  if (!orderId || !customerEmail) {
    throw new Error('orderId and customerEmail are required');
  }

  ctx.log.info(`Preparing reminder for order ${orderId}: ${amountDue} ${currency} due, to ${customerEmail}`);
  ctx.progress(20, 'Composing the message');

  const message = {
    to: customerEmail,
    subject: `Payment reminder for order ${orderId}`,
    body: `Hello, order ${orderId} still has ${amountDue.toFixed(2)} ${currency} outstanding. Thank you!`,
    attempt: ctx.retryCount + 1,
  };

  if (dryRun || ctx.isTestRun && !ctx.http) {
    ctx.log.warn('Dry run: the reminder was composed but not sent.');
    ctx.setResult({ orderId, sentTo: customerEmail, sent: false, dryRun: true, message });
    return;
  }

  ctx.progress(50, 'Calling the reminder API');
  const response = ctx.http.fetch('https://httpbin.org/post', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json', 'X-Order-Id': String(orderId) },
    body: message,
  });
  if (!response.ok) {
    throw new Error(`The reminder API answered ${response.status}`);
  }

  const echoed = response.json();
  ctx.progress(100, 'Reminder sent');
  ctx.log.info(`Reminder for ${orderId} accepted; the API saw ${echoed.headers['Content-Length']} bytes`);
  ctx.setResult({
    orderId,
    sentTo: customerEmail,
    sent: true,
    reminderId: echoed.headers['X-Amzn-Trace-Id'] || `rem-${ctx.id.slice(0, 8)}`,
    apiSawBody: echoed.json,
    attempt: ctx.retryCount + 1,
  });
}
