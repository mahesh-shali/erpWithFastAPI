# Production model server for the chat's "Local model" (your fine-tuned erp-sql) on Render.
#
#   Render (HTTPS) -> Caddy :$PORT  -- Bearer $OLLAMA_API_KEY, only /v1/chat/completions + /v1/models --
#                  -> Ollama 127.0.0.1:11434 (never exposed: its API can pull/delete models and has no auth)
#
# The weights are not in the image or the repo: on start, start.sh downloads them from MODEL_URL (the private
# Hugging Face repo `python -m erp_ml.publish` uploaded to) and registers them with Ollama.
#
# Local test (after `python -m erp_ml.publish --dry-run`):
#   docker build -t erp-llm ml/deploy
#   docker run --rm -p 10000:10000 -e OLLAMA_API_KEY=test -e MODEL_DIR=/bundle \
#     -v "$PWD/ml/outputs/bundle:/bundle:ro" erp-llm
#   curl -H "Authorization: Bearer test" localhost:10000/v1/models
FROM caddy:2.9.1 AS caddy

# Same version as the Ollama that built the Modelfile (ollama --version)
FROM ollama/ollama:0.40.18
RUN apt-get update \
 && apt-get install -y --no-install-recommends curl ca-certificates \
 && rm -rf /var/lib/apt/lists/*
COPY --from=caddy /usr/bin/caddy /usr/bin/caddy
COPY Caddyfile /etc/caddy/Caddyfile
COPY start.sh /start.sh
RUN chmod +x /start.sh

ENV OLLAMA_HOST=127.0.0.1:11434 \
    OLLAMA_KEEP_ALIVE=-1 \
    OLLAMA_NUM_PARALLEL=1 \
    OLLAMA_MAX_LOADED_MODELS=1 \
    MODEL_NAME=erp-sql \
    PORT=10000
EXPOSE 10000
ENTRYPOINT ["/start.sh"]
