# Production model server for erp-tiny (the from-scratch model) on Render: the chat's "Local model".
#
#   Render (HTTPS) -> erp_ml.scratch.serve :$PORT   (OpenAI-compatible; every /v1 call needs
#                     "Authorization: Bearer $ERP_TINY_API_KEY", the AI service's LOCAL_LLM_API_KEY)
#
# CPU only, ~17.5M parameters: fits Render's free plan (512 MB). The weights are not in the image or the repo:
# start.sh downloads them from MODEL_URL (the private Hugging Face repo `python -m erp_ml.scratch.publish`
# uploaded to). Build context = the repository root (it needs ml/erp_ml and ai-service/app/sql_guard.py).
#
# Local test (after `python -m erp_ml.scratch.publish --dry-run`), with Render's free-plan limits:
#   docker build -f ml/deploy-tiny/Dockerfile -t erp-tiny .
#   docker run --rm -p 10000:10000 -m 512m --cpus 0.1 -e ERP_TINY_API_KEY=local-test-key-123 \
#     -v "$PWD/ml/outputs/erp-tiny/bundle:/model:ro" erp-tiny
#   curl -H "Authorization: Bearer local-test-key-123" localhost:10000/v1/models
FROM python:3.12-slim

ENV PYTHONDONTWRITEBYTECODE=1 PYTHONUNBUFFERED=1 PIP_NO_CACHE_DIR=1 PIP_DISABLE_PIP_VERSION_CHECK=1
RUN apt-get update \
 && apt-get install -y --no-install-recommends curl ca-certificates \
 && rm -rf /var/lib/apt/lists/*

# CPU build of PyTorch (~200 MB instead of ~2.5 GB with CUDA)
COPY ml/deploy-tiny/requirements.txt /tmp/requirements.txt
RUN pip install --index-url https://download.pytorch.org/whl/cpu torch==2.6.0 \
 && pip install -r /tmp/requirements.txt

# Only what serving needs: the erp_ml package and the chat's SQL guard (serve checks its own SQL with it)
COPY ai-service/app/__init__.py ai-service/app/sql_guard.py /srv/ai-service/app/
COPY ml/erp_ml /srv/ml/erp_ml
COPY ml/deploy-tiny/start.sh /start.sh
RUN chmod +x /start.sh \
 && useradd --create-home --uid 10001 app \
 && mkdir /model && chown app /model

USER app
WORKDIR /srv/ml
# One thread: Render's free plan gives 0.1 CPU, and PyTorch would otherwise start a thread per *host* core
ENV PORT=10000 MODEL_DIR=/model OMP_NUM_THREADS=1 MKL_NUM_THREADS=1
EXPOSE 10000
ENTRYPOINT ["/start.sh"]
