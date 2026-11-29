"""Request/response models shared by the REST and gRPC transports."""
from typing import Literal

from pydantic import BaseModel, Field

class HistoryTurn(BaseModel):
    role: Literal["user", "assistant"]
    content: str = Field(max_length=4000)


class ChatRequest(BaseModel):
    question: str = Field(min_length=1, max_length=1000)
    history: list[HistoryTurn] = Field(default_factory=list, max_length=10)
    # Which LLM answers (llm.GROQ / llm.LOCAL); None or "" = the server default (LLM_PROVIDER)
    provider: str | None = Field(default=None, max_length=32, pattern=r"^[a-z0-9_-]*$")


class ChatResponse(BaseModel):
    answer: str
    sql: list[str]
    columns: list[str]
    rows: list[list]
    cached: bool = False
    latency_ms: int = 0
    provider: str = ""      # the provider and model that produced the answer
    model: str = ""


class ProviderInfo(BaseModel):
    name: str               # value for ChatRequest.provider
    label: str              # e.g. "Groq (cloud)"
    model: str


class ProvidersResponse(BaseModel):
    default: str | None
    providers: list[ProviderInfo]
