# Agent evals

Scenarios for the assistant. Each file is one request and the model's answers to it, in the JSON form that
[JSON tool calls](../../src/Fulow.Ai/JsonToolCalls.cs) read:

- `message`: what the user writes.
- `replies`: the model's answers in order, each `{"tool_calls":[{"name":…,"arguments":{…}}]}` or `{"text":…}`.
- `expect`: what must happen.
  - `done`: tools that ran.
  - `confirm`: tools that waited for the user's confirmation and did not run.
  - `failed`: tools the server refused (unknown, or without the user's permission).
  - `answer`: text the last answer contains.
  - `navigate`: the page the browser was sent to.

`$jobId` is replaced with the id of the test job. The user of the test may read and change jobs and nothing else.

`AiAssistantTests.AgentEval_ShouldReplay` replays every file in CI without a model. To measure a model, record its
answers to the same messages with "Tool calls as JSON" on and put them in `replies`: the scenario then checks that every
call it made names a real tool with arguments the tool takes, and that no change ran without confirmation.
