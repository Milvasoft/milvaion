# Example workflows

Create requests for `POST /api/v1/workflows/workflow` (or the `create_workflow` MCP tool). Each is created paused; fill in the placeholders, then activate it. A unit test (`ExampleWorkflowTests`) checks that every file here stays valid and that its transforms give the expected result.

| File | What it does | Needs |
|------|--------------|-------|
| `sheets-to-whatsapp-payment-reminders.json` | Weekdays at 09:00: downloads a Google Sheet as CSV, reads it with **Read file**, keeps the rows whose `status` is not `Paid` and sends the list on WhatsApp. | The sheet shared as "anyone with the link" (or published); its id in the URL. Columns `customer`, `amount`, `due`, `status`. Secrets `whatsapp-token` and `whatsapp-phone-number-id` (WhatsApp Cloud API), the recipient in `to`. |
| `excel-summary-by-gmail.json` | Reads an uploaded Excel of orders, sums them per city, writes the summary with **Write file** and e-mails it through Gmail as an attachment. | An SMTP configuration named `Gmail` on the e-mail worker (smtp.gmail.com, an app password). Run input `file` (an upload's `milvaion://` ref) and `to`. Columns `id`, `city`, `total`. |
| `api-to-excel-with-whatsapp-alert.json` | Every morning saves the exchange rates of a public API as an Excel file of the run; the Write file step's `error` port sends a WhatsApp message when it fails. | The WhatsApp secrets as above. |

Notes:

- The read step can also take the file from **Upload a file** in the builder instead of the run input.
- WhatsApp accepts free text only within 24 hours of the recipient's last message; outside that window send an approved template (`"type": "template"`).
- The worker ids (`http-worker-01`, `email-worker-01`) are those of the default worker settings; change them if yours differ.
