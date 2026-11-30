# Example dashboard scripts

Realistic scripts for the dashboard's **Scripts** page, each with a request schema so the job form is generated
for you. `seed-scripts.py` creates and publishes them in a running sample:

```sh
python3 samples/DashboardTestApp/Scripts/seed-scripts.py                 # http://localhost:5210, admin/admin
python3 samples/DashboardTestApp/Scripts/seed-scripts.py --with-lodash   # also downloads lodash as a library
```

Each `*.js` has a sidecar `*.json` with the function name, description, schema, libraries and limits. Running the
seeder again updates the drafts and publishes them, so you can edit a file and re-seed.

| Script | What to try |
| --- | --- |
| `Scripts.Orders.SendReminder` | Schedule it with an order; it calls `https://httpbin.org/post` through `ctx.http.fetch` and publishes the reminder id. Set `dryRun` to skip the call. Give the job retries and watch the attempt number in the result. |
| `Scripts.Reports.DailySummary` | A cron candidate: put it on `0 7 * * *` with `{"departments":["sales","support"]}`. Uses the `tq-text` library for money and title formatting, reports progress per department. |
| `Scripts.Data.ImportBatch` | Long-running work with progress and cooperative cancellation. Schedule with `{"pages":30}` and cancel it from the job's page; schedule with `{"failOnFirstAttempt":true}` and `Retries = 2` to watch a retry succeed. |
| `Scripts.Chain.PrepareInvoice` → `Scripts.Chain.EmailInvoice` | In the chain builder, start with PrepareInvoice (request: a customer and items) and add EmailInvoice as an *On success* child. The child reads the parent's published invoice through `ctx.parentResult`. |
| `Scripts.Alerts.CheckThreshold` | A check that warns or fails on a metric. Put it on a cron with `{"metric":"queue-depth","value":120,"warnAbove":100,"failAbove":500}` and see the warning in the execution log; raise `value` above `failAbove` to see a failure. |
| `Scripts.Demo.Faulty` | Throws on purpose on its third line of work so you can see how a script error is reported: name, line, column and stack in the job's exception details. |

Libraries:

- `tq-text` (`libraries/tq-text.js`): a small hand-written helper set (`slugify`, `titleCase`, `formatMoney`, `pad`) that
  shows how a library defines globals for scripts.
- `lodash` (optional, `--with-lodash`): the real `lodash.min.js` UMD build from jsDelivr, to show that unmodified
  single-file builds load as libraries.

Everything here runs inside the sample under the limits from `AddScripting`; the sample allows HTTP only to `httpbin.org`.
