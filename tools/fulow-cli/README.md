# fulow CLI

Manage [Fulow](https://github.com/Milvasoft/fulow) jobs and workflows from the command line and from YAML files kept in Git.

```bash
fulow login --url https://fulow.example.com --api-key "$KEY"
fulow export --kind all > fulow.yaml   # bring existing jobs and workflows under version control
fulow diff -f jobs.yaml           # what would change
fulow apply -f jobs.yaml --prune  # make the server match the file
fulow trigger nightly-report --follow
```

User guide: [Jobs as Code](../../docs/portaldocs/29-jobs-as-code.md).

## Commands

| Command | What it does |
|---------|--------------|
| `login` | Check and save the URL and api key. `FULOW_URL` / `FULOW_API_KEY` override it. `--project` / `FULOW_PROJECT` name the project every command is meant for. |
| `apply -f FILE` | Create or update jobs, then workflows, to match the files. `--dry-run` only prints the plan. `--prune` deletes managed workflows and jobs missing from them. `--allow-replace` permits delete-and-recreate for job fields the API cannot change in place. `--force` overwrites workflows changed on the server since the last apply. `--trigger-tokens-file` saves the tokens of new webhook triggers. |
| `diff -f FILE` | Show what `apply` would do. `--exit-code` exits 2 when there are changes. |
| `export` | Write current jobs (`--kind workflow` or `all` for workflows) as `fulow/v1` YAML. |
| `get jobs\|workers\|occurrences` | List things. `-o table\|json\|yaml`. |
| `trigger JOB` | Run a job now. `--follow` streams its logs. |
| `logs OCCURRENCE` | Show an occurrence's logs. `--job NAME` for the newest run, `-f` to follow. |
| `schema` | List the fields of the job schema, the workflow node types, overlap policies and trigger kinds. |
| `import SOURCE FILE\|DIR...` | Import jobs and workflows from `n8n`, `kestra`, `crontab`, `kubernetes`, `hangfire`, `quartz` or `temporal` exports. `--dry-run` prints the plan. `--key` imports only some items. `--http-worker`, `--command-worker`, `--sql-worker`, `--target-worker`, `--time-zone`, `--crontab-format` shape the plan. `--files-out FILE.zip` saves the generated job stubs and worker configuration. Re-importing the same files updates or skips, never duplicates. |

## The YAML Schema

```yaml
apiVersion: fulow/v1
kind: Job                 # or JobList with items:
metadata:
  name: nightly-report    # display name; the key apply matches on
spec:
  worker: reporter-worker
  jobName: ReportJob
  cron: "0 0 2 * * *"     # six fields, seconds first
  jobData: {format: pdf}
```

Workflows are `kind: Workflow` documents; a `kind: List` can mix both (`items` name their `kind`). Steps reference jobs by display name and each other by `key`, so a file holds no server id and can be applied to any environment. Every node type of the API is supported (Task, Condition, Merge, Switch, Delay, WaitForEvent, Approval, ForEach, SubWorkflow, Agent, Transform, KvStore, FileData, Knowledge, TryCatch); a step may be `disabled: true`, and the steps inside a TryCatch or an inline ForEach go under the step's `body: {steps, edges}`. See [Workflows as Code](../../docs/portaldocs/29-jobs-as-code.md#workflows-as-code).

The job schema lives in [`pkg/spec/fields.go`](pkg/spec/fields.go) as a table with one entry per field. Each entry names the YAML key and the matching properties of the create command, the update command and the job detail response. When the API gains a job field, add one entry:

```go
{Name: "timeZone", Kind: KString, Create: "timeZone", Update: "timeZone", Detail: "timeZone",
	Doc: "IANA time zone the cron expression is evaluated in."},
```

Parsing, validation, diffing, `apply`, `export` and `fulow schema` all pick it up. Leave `Update` empty if the API cannot change the field in place; `apply` then replaces the job when it changes. A breaking change to the schema means a new `apiVersion`.

## Layout

| Path | Contents |
|------|----------|
| `pkg/client` | REST client for the jobs, occurrences, workers and workflows endpoints. The Terraform provider uses it too. |
| `pkg/spec` | The `fulow/v1` schema, normalisation and the plan `apply` and `diff` act on. `workflow*.go` hold the workflow kind: parsing, the canonical form, the plan with its conflict rules, and applying one workflow, which `fulow_workflow` reuses. |
| `pkg/fakeapi` | In-memory fake of the API for unit tests. |
| `internal/cmd` | The commands. |

## Development

```bash
go test ./...
go build -o fulow .
```

The end-to-end test runs against a real Fulow and is skipped by default:

```bash
FULOW_E2E=1 FULOW_E2E_URL=http://localhost:5000 FULOW_E2E_API_KEY=... \
FULOW_E2E_WORKER_ID=sample-worker FULOW_E2E_JOB_NAME=TestJob go test ./internal/cmd -run TestE2E
```

[`tools/scripts/create-dev-api-key.py`](../scripts/create-dev-api-key.py) creates a suitable key on a local stack from the root password.

## Releasing

Push a `cli-vX.Y.Z` tag. [`cli-release.yml`](../../.github/workflows/cli-release.yml) runs the tests, builds Linux, macOS and Windows binaries (amd64 and arm64) with GoReleaser and attaches them to a GitHub release of that tag.
