// Builds a daily summary per department. Meant for a cron such as "0 7 * * *".
// Uses the tq-text library (formatMoney, titleCase) so you can see a library in use.
async function run(ctx) {
  const departments = (ctx.request && ctx.request.departments) || ['sales', 'support', 'operations'];
  const date = (ctx.request && ctx.request.date) || ctx.scheduledFor.slice(0, 10);
  ctx.log.info(`Daily summary for ${date}: ${departments.length} department(s)`);

  // Deterministic sample figures derived from the date, so re-running a day gives the same numbers.
  let seed = 0;
  for (const ch of date) seed = (seed * 31 + ch.charCodeAt(0)) % 100000;
  const next = () => {
    seed = (seed * 9301 + 49297) % 233280;
    return seed / 233280;
  };

  const rows = [];
  departments.forEach((department, index) => {
    ctx.throwIfCancelled();
    const tickets = Math.floor(next() * 400);
    const revenue = Math.round(next() * 50000 * 100) / 100;
    const line = `${tqText.titleCase(department)}: ${tickets} tickets, ${tqText.formatMoney(revenue, 'EUR')}`;
    ctx.log.info(line);
    rows.push({ department, slug: tqText.slugify(department), tickets, revenue });
    ctx.progress(Math.round(((index + 1) / departments.length) * 100), line);
  });

  const total = rows.reduce((sum, row) => sum + row.revenue, 0);
  ctx.setResult({
    date,
    rows,
    totalRevenue: Math.round(total * 100) / 100,
    headline: `${tqText.formatMoney(total, 'EUR')} across ${rows.length} departments on ${date}`,
  });
}
