# Load test

How many jobs a second Fulow runs with several API and worker instances. Each run starts an empty stack of
`deploy/compose/all-in-one.yml` (`docker compose -p fulow-load`), creates one-time HTTP jobs that are all due at the same
second, reads the times from the database and removes the stack.

```bash
node tools/load-test/run.mjs
```

| Variable | Default | |
|---|---|---|
| `SHAPES` | `1x1,2x1,1x2,2x2,3x3` | API instances x workers, up to 4 API instances |
| `JOBS` | 5000 | Jobs of one run |
| `RUNS` | 2 | Runs of each shape |
| `FULOW_VERSION` | as in the compose file | Tag of the API image |
| `LOAD_PORT` | 5066 | First of the four ports the API instances use |
| `KEEP=1` | | Leave the last stack up |

Stop other work on the machine first, and compare only runs of the same machine.
