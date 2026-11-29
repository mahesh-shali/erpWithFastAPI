#!/bin/sh
# Downloads erp-tiny's weights (unless MODEL_DIR already has them) and starts the OpenAI-compatible server.
#
#   ERP_TINY_API_KEY  required (16+ characters); the AI service's LOCAL_LLM_API_KEY must be the same value
#   MODEL_URL         https://huggingface.co/<user>/<repo>/resolve/<commit>   (printed by erp_ml.scratch.publish)
#   HF_TOKEN          read token for that private repo
#   MODEL_DIR         where the weights live (default /model; mount a bundle there for a local docker run)
set -eu

if [ -z "${ERP_TINY_API_KEY:-}" ] || [ "${#ERP_TINY_API_KEY}" -lt 16 ]; then
  echo "ERP_TINY_API_KEY must be set (16+ characters)" >&2
  exit 1
fi

if [ ! -f "$MODEL_DIR/model.pt" ]; then
  if [ -z "${MODEL_URL:-}" ]; then
    echo "Set MODEL_URL (or mount a bundle at $MODEL_DIR)" >&2
    exit 1
  fi
  for f in model.pt tokenizer.json; do
    echo "Downloading $f ..."
    if [ -n "${HF_TOKEN:-}" ]; then
      curl -fsSL --retry 4 --retry-delay 5 -H "Authorization: Bearer $HF_TOKEN" -o "$MODEL_DIR/$f" "$MODEL_URL/$f"
    else
      curl -fsSL --retry 4 --retry-delay 5 -o "$MODEL_DIR/$f" "$MODEL_URL/$f"
    fi
  done
fi

# The key stays in the environment (not on the command line, where `ps` would show it)
exec python -m erp_ml.scratch.serve --host 0.0.0.0 --port "$PORT" --model-dir "$MODEL_DIR" --device cpu
