"""LLM providers the chat can use: Groq (cloud) and a local model on your own machine.

Both speak the OpenAI chat-completions API with tool calling, so the same NL2SQLAgent loop, SQL guard and
RLS apply to either; only the client, model and a few limits differ:

  groq   groq.AsyncGroq          GROQ_API_KEY, GROQ_MODEL
  local  openai.AsyncOpenAI      LOCAL_LLM_BASE_URL (Ollama, LM Studio, llama.cpp, vLLM), LOCAL_LLM_MODEL

A provider is offered only when it is configured. The client may pick one per question (`provider` in the
chat request); otherwise LLM_PROVIDER is used, or the first configured one.
"""
from dataclasses import dataclass
from typing import Any

import groq
import openai

from .agent import NL2SQLAgent
from .config import Settings
from .db import SqlExecutor

GROQ = "groq"
LOCAL = "local"
LABELS = {GROQ: "Groq (cloud)", LOCAL: "Local model"}


@dataclass(frozen=True)
class Provider:
    name: str
    label: str
    agent: NL2SQLAgent

    @property
    def model(self) -> str:
        return self.agent.model

    def describe(self) -> dict[str, Any]:
        return {"name": self.name, "label": self.label, "model": self.model}


class ProviderNotAvailable(Exception):
    pass


class LlmProviders:
    """The configured providers (in display order) and the default one."""

    def __init__(self, providers: list[Provider], default: str | None = None):
        self._by_name = {p.name: p for p in providers}
        self.default = default if default in self._by_name else next(iter(self._by_name), None)

    @classmethod
    def single(cls, agent: NL2SQLAgent, name: str = GROQ) -> "LlmProviders":
        return cls([Provider(name, LABELS.get(name, name), agent)])

    def __iter__(self):
        return iter(self._by_name.values())

    def pick(self, name: str | None) -> Provider:
        """`name` = the client's choice; None/"" = the default."""
        chosen = name or self.default
        provider = self._by_name.get(chosen) if chosen else None
        if provider is None:
            if not self._by_name:
                raise ProviderNotAvailable("No AI model is configured on the server.")
            names = ", ".join(self._by_name)
            raise ProviderNotAvailable(f"The AI model '{chosen}' is not available. Available: {names}.")
        return provider

    def describe(self) -> dict[str, Any]:
        return {"default": self.default, "providers": [p.describe() for p in self]}


def build_providers(s: Settings, executor: SqlExecutor) -> tuple[LlmProviders, list[Any]]:
    """Returns the providers and the SDK clients to close on shutdown."""
    common = dict(max_steps=s.agent_max_steps, max_rows=s.max_result_rows, rows_to_model=s.rows_sent_to_model)
    providers: list[Provider] = []
    clients: list[Any] = []

    if s.groq_api_key:
        client = groq.AsyncGroq(api_key=s.groq_api_key, max_retries=3, timeout=60)
        clients.append(client)
        providers.append(Provider(GROQ, LABELS[GROQ], NL2SQLAgent(
            client, executor, model=s.groq_model, max_tokens=s.llm_max_tokens,
            concurrency=s.llm_max_concurrency, **common)))

    if s.local_llm_base_url:
        # max_retries=0: a local server that is down or out of memory won't recover within seconds
        client = openai.AsyncOpenAI(base_url=s.local_llm_base_url.rstrip("/"), api_key=s.local_llm_api_key or "local",
                                    max_retries=0, timeout=s.local_llm_timeout_seconds)
        clients.append(client)
        providers.append(Provider(LOCAL, LABELS[LOCAL], NL2SQLAgent(
            client, executor, model=s.local_llm_model, max_tokens=s.local_llm_max_tokens,
            concurrency=s.local_llm_max_concurrency, token_param="max_tokens", text_tool_calls=True, **common)))

    return LlmProviders(providers, s.llm_provider.lower()), clients
