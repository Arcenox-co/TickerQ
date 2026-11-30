// First step of a chain: turns an order into an invoice and publishes it as the result,
// which the next step (Scripts.Chain.EmailInvoice) reads through ctx.parentResult.
async function run(ctx) {
  const { customer, items, taxRate = 0.2 } = ctx.request;
  if (!Array.isArray(items) || items.length === 0) {
    throw new Error('An invoice needs at least one item');
  }

  ctx.log.info(`Preparing an invoice for ${customer.name} with ${items.length} item(s)`);
  const lines = items.map((item, index) => {
    const net = Math.round(item.quantity * item.unitPrice * 100) / 100;
    ctx.progress(Math.round(((index + 1) / items.length) * 90), `Priced ${item.sku}`);
    return { sku: item.sku, quantity: item.quantity, unitPrice: item.unitPrice, net };
  });

  const net = lines.reduce((sum, line) => sum + line.net, 0);
  const tax = Math.round(net * taxRate * 100) / 100;
  const invoice = {
    number: `INV-${ctx.scheduledFor.slice(0, 10).replace(/-/g, '')}-${ctx.id.slice(0, 6).toUpperCase()}`,
    customer,
    lines,
    net: Math.round(net * 100) / 100,
    tax,
    total: Math.round((net + tax) * 100) / 100,
    currency: 'EUR',
  };

  ctx.progress(100, `Invoice ${invoice.number} ready`);
  ctx.setResult(invoice);
}
