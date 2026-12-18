# Browser tests

A browser goes through a new Fulow: the first-run setup, a workflow from a template, a new user, two-step sign-in. The
tests start their own stack (`docker compose -p fulow-e2e`, PostgreSQL and the API on port 5077) and remove it at the end.

```bash
docker build -f src/Fulow.Api/Dockerfile -t milvasoft/fulow-api:e2e .
cd tests/e2e
npm ci
npx playwright install chromium   # or use the installed Chrome: E2E_CHANNEL=chrome
npm test
```

| Variable | |
|---|---|
| `FULOW_VERSION` | Tag of the API image, `e2e` by default |
| `E2E_PORT` | Port of the stack, 5077 by default |
| `E2E_KEEP=1` | Leave the stack up afterwards |
| `E2E_CHANNEL=chrome` | Use the installed Chrome |
