// Fails on purpose, so you can see how a script error is reported: the script's name, the line and
// column, and the JavaScript stack end up in the job's exception details and in the test-run dialog.
async function run(ctx) {
  ctx.log.info('Starting some work that will go wrong');
  const settings = loadSettings();
  ctx.log.info(`Loaded ${Object.keys(settings).length} settings`);
  const value = settings.missing.toUpperCase(); // TypeError: settings.missing is undefined
  ctx.setResult({ value });
}

function loadSettings() {
  return { region: 'eu-west', retries: 3 };
}
