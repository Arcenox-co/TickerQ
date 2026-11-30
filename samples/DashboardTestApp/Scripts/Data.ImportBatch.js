// Imports data page by page: long-running work with progress, cooperative cancellation, and a way to
// provoke a failure on the first attempt so retries can be observed.
async function run(ctx) {
  const pages = Math.max(1, Math.min(200, (ctx.request && ctx.request.pages) || 10));
  const failOnFirstAttempt = !!(ctx.request && ctx.request.failOnFirstAttempt);

  if (failOnFirstAttempt && ctx.retryCount === 0) {
    ctx.log.warn('Simulating a transient failure on the first attempt; the retry will succeed.');
    throw new Error('Upstream import service is temporarily unavailable (simulated)');
  }

  let imported = 0;
  for (let page = 1; page <= pages; page++) {
    // Cancellation from the dashboard sets ctx.cancelled; the host also stops the script between statements.
    ctx.throwIfCancelled();

    // Simulate a page of work: ~250 ms of CPU-bound hashing.
    let hash = page;
    for (let i = 0; i < 60000; i++) hash = (hash * 1103515245 + 12345) % 2147483648;
    imported += 50;

    ctx.progress(Math.round((page / pages) * 100), `Imported page ${page} of ${pages} (${imported} rows)`);
    if (page % 5 === 0) ctx.log.info(`Checkpoint: ${imported} rows after ${page} pages (hash ${hash})`);
  }

  ctx.setResult({ pages, imported, attempt: ctx.retryCount + 1 });
}
