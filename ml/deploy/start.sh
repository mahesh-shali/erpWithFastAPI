#!/bin/sh
# Starts Ollama, loads the fine-tuned model, then serves it through Caddy (see Dockerfile).
#
#   OLLAMA_API_KEY  required; the AI service's LOCAL_LLM_API_KEY must be the same value
#   MODEL_URL       https://huggingface.co/<user>/<repo>/resolve/<commit>   (printed by erp_ml.publish)
#   HF_TOKEN        read token for that private repo
#   MODEL_DIR       instead of MODEL_URL: a folder holding Modelfile + model.gguf (local docker run)
#   MODEL_NAME      Ollama name; the AI service's LOCAL_LLM_MODEL (default erp-sql)
set -eu

if [ -z "${OLLAMA_API_KEY:-}" ] || [ "${#OLLAMA_API_KEY}" -lt 16 ]; then
  echo "OLLAMA_API_KEY must be set (16+ characters)" >&2
  exit 1
fi

ollama serve &
OLLAMA_PID=$!
i=0
until ollama list >/dev/null 2>&1; do
  i=$((i + 1)); [ "$i" -gt 60 ] && { echo "ollama did not start" >&2; exit 1; }
  sleep 1
done

if ! ollama show "$MODEL_NAME" >/dev/null 2>&1; then
  if [ -n "${MODEL_DIR:-}" ]; then
    dir="$MODEL_DIR"
  elif [ -n "${MODEL_URL:-}" ]; then
    dir=/tmp/model
    mkdir -p "$dir"
    for f in Modelfile model.gguf; do
      echo "Downloading $f ..."
      if [ -n "${HF_TOKEN:-}" ]; then
        curl -fsSL --retry 4 --retry-delay 5 -H "Authorization: Bearer $HF_TOKEN" -o "$dir/$f" "$MODEL_URL/$f"
      else
        curl -fsSL --retry 4 --retry-delay 5 -o "$dir/$f" "$MODEL_URL/$f"
      fi
    done
  else
    echo "Set MODEL_URL (or MODEL_DIR)" >&2
    exit 1
  fi
  (cd "$dir" && ollama create "$MODEL_NAME" -f Modelfile)
  [ "$dir" = /tmp/model ] && rm -rf /tmp/model   # Ollama keeps its own copy
fi

# Load the weights into memory now, so the first question doesn't wait for it
curl -fsS http://127.0.0.1:11434/api/generate -d "{\"model\":\"$MODEL_NAME\",\"keep_alive\":-1}" >/dev/null
echo "Model $MODEL_NAME loaded; serving on :$PORT"

caddy run --config /etc/caddy/Caddyfile --adapter caddyfile &
CADDY_PID=$!
# Exit (and let Render restart us) if either process dies
while kill -0 "$OLLAMA_PID" 2>/dev/null && kill -0 "$CADDY_PID" 2>/dev/null; do sleep 5; done
echo "ollama or caddy exited" >&2
exit 1
