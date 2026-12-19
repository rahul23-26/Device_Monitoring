FROM python:3.13-slim
WORKDIR /srv
ENV PYTHONDONTWRITEBYTECODE=1 PYTHONUNBUFFERED=1 EDGEAI_MODELS_ROOT=/var/lib/edgeai/models
COPY requirements.txt .
RUN pip install --no-cache-dir -r requirements.txt
COPY app ./app
RUN useradd --system --uid 10001 edgeai && mkdir -p /var/lib/edgeai/models && chown -R edgeai /var/lib/edgeai
USER edgeai
HEALTHCHECK --interval=15s --timeout=5s --start-period=20s --retries=4 \
  CMD ["python", "-c", "import socket; socket.create_connection(('127.0.0.1', 8100), 3).close()"]
# Loopback only: the agent runs in the same network namespace (sidecar / same host).
CMD ["python", "-m", "uvicorn", "app.main:app", "--host", "127.0.0.1", "--port", "8100", "--log-level", "warning"]
