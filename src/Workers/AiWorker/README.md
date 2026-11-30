# Milvaion AI Worker

Sends a prompt to Claude, OpenAI (ChatGPT, or any OpenAI-compatible API) or Gemini and returns the answer as the job result. Run it on a schedule, or use it as a workflow step and map its `Text` or `Json` output into the next step.

Full guide: [docs/portaldocs/35-ai-worker.md](../../../docs/portaldocs/35-ai-worker.md)

## Quick start

1. Add a provider under `AiConfig:Providers` in `appsettings.json` (type `Anthropic`, `OpenAI` or `Gemini`) and give its key through an environment variable, for example `AiConfig__Providers__Claude__ApiKey`.
2. Run the worker. It registers the `AiPromptJob` job.
3. Create a job for `AiPromptJob`:

```json
{
  "configName": "Claude",
  "prompt": "Summarize this in three bullet points:\n{{text}}",
  "variables": { "text": "..." }
}
```

## Docker

```bash
docker build -f src/Workers/AiWorker/Dockerfile -t milvasoft/milvaion-ai-worker:1.0.0 .
```
