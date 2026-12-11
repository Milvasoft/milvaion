# HTTP Worker

Built-in worker for making HTTP/HTTPS requests from Milvaion scheduler.

## Job: RequestSenderJob

Sends HTTP requests with full customization (headers, body, authentication, etc.).

**Job Data:**

```json
{
  "Url": "https://api.example.com/webhook",
  "Method": "POST",
  "Headers": {
    "Authorization": "Bearer your-token",
    "Content-Type": "application/json"
  },
  "Body": "{\"event\":\"user_created\",\"userId\":123}",
  "TimeoutSeconds": 30
}
```

**Supported Methods:**
- GET
- POST
- PUT
- PATCH
- DELETE

## Job: WebScrapeJob

Reads a web page into JSON: values by CSS selector, lists of repeating elements (product cards, table rows),
next-page links, the page's metadata (title, description, Open Graph, JSON-LD) and its readable text.

**Job Data:**

```json
{
  "Url": "https://shop.example.com/laptops",
  "Render": "Auto",
  "Fields": {
    "title": "h1",
    "total": { "selector": ".result-count", "type": "Number" }
  },
  "Items": {
    "Selector": ".product",
    "Fields": {
      "name": "h2",
      "price": { "selector": ".price", "type": "Number" },
      "url": "a @href",
      "image": "img @src",
      "inStock": { "selector": ".in-stock", "type": "Exists" }
    },
    "Limit": 200
  },
  "Pagination": { "NextSelector": "a[rel=next]", "MaxPages": 5, "DelayMs": 1000 },
  "RequiredFields": ["items"],
  "IncludeText": false
}
```

- A field is a selector string (`"h1"`, `"a @href"`, `"meta[name=description] @content"`) or an object with
  `selector`, `attribute` (`text`, `html`, `outerHtml` or any attribute), `all` (every match as a list),
  `type` (`String`, `Number`, `Url`, `Exists`, `Html`) and `regex` (keeps group 1).
- `Number` reads `₺1.234,56`, `$1,234.56` and `1 234,5` alike. Links and image sources come back as absolute URLs.
- Page fields are read from the first page; items are collected from every page.
- `RequiredFields` fails the job when a field (or `items`) comes back empty, so a changed site shows up as a
  failure instead of empty data.
- Timeouts, 429 and 5xx answers are retried per page (`MaxAttempts`, honouring `Retry-After`).

**Render modes:**

| Mode | What happens |
|---|---|
| `Http` | A plain request. Fast; sees the HTML the server sends. |
| `Browser` | A headless Chrome runs the page's JavaScript first. Options under `Browser`: `WaitForSelector`, `WaitMs`, `Scrolls` (infinite scroll), `LoadMedia`. |
| `Auto` (default) | A plain request; when required data (or the first field, or the items) is missing and a browser is configured, the page is loaded again in the browser. |

**Browser setup.** The browser is a separate container that speaks the Chrome DevTools protocol; the worker drives
it, so the worker image stays small. Each page gets its own browser context (no shared cookies), and every request
the page makes is checked against `HttpWorker:Security` the same way as the worker's own requests. Images, fonts and
media are not loaded unless `LoadMedia` is set.

```yaml
  chrome:
    image: chromedp/headless-shell:stable
    shm_size: 1gb
    restart: unless-stopped
    networks: [milvaion-network]

  http-worker:
    environment:
      HttpWorker__Browser__Endpoint: http://chrome:9222
      HttpWorker__Browser__MaxConcurrentPages: "4"
```

Do not publish port 9222 outside the internal network: anyone who reaches it controls the browser.

## Running

### Docker
```bash
docker run -d --name http-worker \
  --network milvaion_milvaion-network \
  milvaion-http-worker
```

### Development
```bash
cd src/Workers/HttpWorker
dotnet run
```

## Features

- All HTTP methods (GET, POST, PUT, PATCH, DELETE)
- Custom headers
- Request body (JSON, form-data, etc.)
- Configurable timeout
- Response logging
- Error handling with retries

## Use Cases

- Webhook notifications
- API integrations
- Data synchronization
- Third-party service calls
- Microservice communication
