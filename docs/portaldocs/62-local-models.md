---
id: local-models
title: "Local and Small Models"
sidebar_label: "Local and Small Models"
sidebar_position: 22.73
description: "Run the Fulow assistant and background agent on models on your own servers (Ollama, vLLM, llama.cpp) or on small cloud models: model profiles, tool calls as JSON, a separate connection for quick steps."
keywords: [fulow local llm, ollama, vllm, llama.cpp, small model, tool calling, json tool calls, model profile]
---

# Local and Small Models

The assistant works with cloud models and with models on your own servers (Ollama, vLLM, llama.cpp and other OpenAI-compatible servers). What it expects from a model is set per [AI connection](./35-ai-worker.md#ai-connections) under **Model**; each field left empty takes the value of the model's family:

| Field | Meaning | Families |
|---|---|---|
| Context window | Tokens the model reads at once. A conversation is summarized when it reaches 60% of it, or `CompactAtTokens`, whichever comes first | Claude 200K; GPT, Llama, larger Qwen and Mistral, DeepSeek 128K; Gemini 1M; small Qwen and Mistral, Gemma 32K; Phi 16K; unknown 32K |
| Tools at once | How many tools the model is offered at once | 8 for a small model, 40 otherwise |
| Small model | A small model always gets the request [written out](./36-ai-assistant.md#understanding-the-request) first, even when `RefineRequests` is off, and keeps only the tools it loaded last | GPT mini/nano, Gemini Flash-Lite, Llama 1-11B, Qwen up to 14B, Ministral and Mistral 7B/Small/Nemo, Phi, Gemma |
| Tool calls as JSON | For models that cannot call tools: the tools are described in the instructions, the model answers with one JSON object (`{"tool_calls":[…]}` or `{"text":…}`) and Fulow turns it into tool calls. The answer then arrives in one piece instead of word by word | Phi, Gemma |
| Use for the assistant's quick steps | Writing requests out and summarizing long conversations go to this connection instead of the conversation's. One connection of a project at most | - |

**Test** on the connections page shows which way of calling tools works with the model. A model that calls the test tool neither way will not work well with the assistant.

A model on your own server has no price, and a [budget](./35-ai-worker.md#budgets) that stops spending refuses a connection without prices. Set both prices of such a connection to 0 to use it next to a budget like that.

A typical split: the conversation on a large cloud model, the quick steps on a small local one. In a closed network, everything local: a 30B-class model or larger for conversations, a small one for the quick steps.

Changes ask for confirmation as the [approval mode](./36-ai-assistant.md#approval-mode) says, whatever the model. The scenarios in `tests/agent-evals` replay recorded answers in CI; to try a model, record its answers to the same messages and replay them (see the README there).

## Testing a Model

**Test** on the AI connections page makes three short calls: one that asks for a one-word answer, then one that offers a weather tool and asks for the weather in Paris, first as a native tool call and, if the model does not call it, through a JSON answer. The result says which way works; set **Tool calls as JSON** when only the second does. Nothing is saved by the test, and the provider may charge for the calls.

## Agent Evals

`tests/agent-evals` holds scenarios: a message, the model's answers to it, and what must happen (which tools ran, which waited for confirmation, which were refused). CI replays them without a model. To compare models, record each model's answers to the same messages with **Tool calls as JSON** on and replay them; the scenario checks that the calls name real tools, take valid arguments and never change anything without confirmation.
