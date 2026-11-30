// Second step of a chain: reads the invoice the parent step published and "emails" it.
// Add it in the chain builder as an "On success" child of Scripts.Chain.PrepareInvoice.
async function run(ctx) {
  if (!ctx.hasParentResult) {
    throw new Error('EmailInvoice must run as a child of PrepareInvoice; no invoice was published by the parent');
  }

  const invoice = ctx.parentResult;
  ctx.log.info(`Emailing invoice ${invoice.number} (${invoice.total} ${invoice.currency}) to ${invoice.customer.email}`);
  ctx.progress(50, 'Rendering the invoice');

  const text = [
    `Invoice ${invoice.number} for ${invoice.customer.name}`,
    ...invoice.lines.map((line) => `  ${line.quantity} x ${line.sku} @ ${line.unitPrice} = ${line.net}`),
    `  Net ${invoice.net}, tax ${invoice.tax}, total ${invoice.total} ${invoice.currency}`,
  ].join('\n');
  ctx.log.info(text);

  ctx.progress(100, 'Invoice emailed');
  ctx.setResult({ emailed: true, to: invoice.customer.email, invoiceNumber: invoice.number, characters: text.length });
}
