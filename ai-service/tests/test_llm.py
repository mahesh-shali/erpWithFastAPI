"""Provider registry (app/llm.py): which LLMs are offered, the default, and picking one per question."""
import groq
import openai
import pytest

from app.agent import NL2SQLAgent
from app.config import Settings
from app.llm import GROQ, LOCAL, LlmProviders, Provider, ProviderNotAvailable, build_providers
from tests.conftest import FakeExecutor, FakeLLM


def settings(**kw) -> Settings:
    return Settings(_env_file=None, **kw)


async def test_only_configured_providers_are_offered():
    llm, clients = build_providers(settings(groq_api_key=""), FakeExecutor())
    assert list(llm) == [] and llm.default is None and clients == []
    with pytest.raises(ProviderNotAvailable, match="No AI model is configured"):
        llm.pick(None)


async def test_groq_and_local_are_built_with_their_own_clients_and_limits():
    s = settings(groq_api_key="gsk_x", groq_model="openai/gpt-oss-120b",
                 local_llm_base_url="http://localhost:11434/v1/", local_llm_model="qwen2.5:7b",
                 local_llm_max_tokens=1024, local_llm_timeout_seconds=120)
    llm, clients = build_providers(s, FakeExecutor())
    try:
        assert [p.name for p in llm] == [GROQ, LOCAL] and llm.default == GROQ
        assert isinstance(clients[0], groq.AsyncGroq) and isinstance(clients[1], openai.AsyncOpenAI)
        assert str(clients[1].base_url).rstrip("/") == "http://localhost:11434/v1"
        local = llm.pick(LOCAL)
        assert local.model == "qwen2.5:7b" and local.agent._token_param == "max_tokens"
        assert local.agent._text_tool_calls is True and local.agent._max_tokens == 1024
        assert llm.pick(GROQ).agent._token_param == "max_completion_tokens"
        assert llm.describe() == {"default": GROQ, "providers": [
            {"name": GROQ, "label": "Groq (cloud)", "model": "openai/gpt-oss-120b"},
            {"name": LOCAL, "label": "Local model", "model": "qwen2.5:7b"}]}
    finally:
        for c in clients:
            await c.close()


async def test_default_follows_llm_provider_and_falls_back_to_a_configured_one():
    s = settings(groq_api_key="gsk_x", local_llm_base_url="http://localhost:11434/v1", llm_provider="Local")
    llm, clients = build_providers(s, FakeExecutor())
    assert llm.default == LOCAL and llm.pick(None).name == LOCAL and llm.pick("").name == LOCAL
    for c in clients:
        await c.close()

    llm, clients = build_providers(settings(local_llm_base_url="http://x/v1", llm_provider="groq"), FakeExecutor())
    assert llm.default == LOCAL  # Groq has no key, so the local model is the default
    for c in clients:
        await c.close()


def test_unknown_provider_is_refused_with_the_available_names():
    llm = LlmProviders.single(NL2SQLAgent(FakeLLM([]), FakeExecutor(), model="m"))
    with pytest.raises(ProviderNotAvailable, match=r"'local' is not available\. Available: groq"):
        llm.pick(LOCAL)


def test_provider_reports_its_model():
    p = Provider(LOCAL, "Local model", NL2SQLAgent(FakeLLM([]), FakeExecutor(), model="llama3.1:8b"))
    assert p.model == "llama3.1:8b" and p.describe()["model"] == "llama3.1:8b"
