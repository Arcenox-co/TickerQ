// Checks a metric against thresholds. Below warnAbove it is fine, above it the run logs a warning, above
// failAbove the run fails so retries, alerts and the execution log show it. A cron candidate.
async function run(ctx) {
  const { metric, value, warnAbove, failAbove } = ctx.request;
  ctx.log.info(`${metric} = ${value} (warn above ${warnAbove}, fail above ${failAbove})`);

  if (value > failAbove) {
    throw new Error(`${metric} is ${value}, above the failure threshold of ${failAbove}`);
  }

  const level = value > warnAbove ? 'warning' : 'ok';
  if (level === 'warning') {
    ctx.log.warn(`${metric} is ${value}, above the warning threshold of ${warnAbove}`);
  }

  ctx.setResult({ metric, value, level, checkedAt: new Date().toISOString() });
}
