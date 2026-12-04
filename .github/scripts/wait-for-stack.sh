#!/usr/bin/env bash
# Waits until the docker-compose stack serves the API through nginx (401 = up, auth required) AND every API
# replica is ready. The first 401 only proves one replica is up: k6 starting while another is still booting gets
# "connection refused", nginx marks the upstreams down and answers 502 "no live upstreams" (the flaky 1-2% of
# failed requests in the k6 smoke test).
# (`docker compose up --wait` can't be used: the one-off `migrator` service exits by design.)
# Usage: wait-for-stack.sh [compose args, e.g. -p erp-k6test --env-file .env.example]
set -u
compose=(docker compose "$@")
code=""
for i in $(seq 1 60); do
  code=$(curl -s -o /dev/null -w '%{http_code}' http://localhost/api/products || true)
  if [ "$code" = "401" ]; then echo "nginx serves the API after $((i * 5))s"; break; fi
  sleep 5
done
if [ "$code" != "401" ]; then
  echo "stack did not come up (last status: $code)"; "${compose[@]}" ps -a; "${compose[@]}" logs --tail=80 migrator api
  exit 1
fi

# Each replica directly, from inside the compose network (the API image has no curl; nginx's busybox has wget).
ips=$("${compose[@]}" ps -q api | xargs docker inspect -f '{{range .NetworkSettings.Networks}}{{.IPAddress}} {{end}}')
for ip in $ips; do
  for i in $(seq 1 60); do
    if "${compose[@]}" exec -T nginx wget -q -O /dev/null "http://$ip:8080/health/ready" 2>/dev/null; then
      echo "api replica $ip is ready"; break
    fi
    if [ "$i" = 60 ]; then echo "api replica $ip never became ready"; "${compose[@]}" logs --tail=80 api; exit 1; fi
    sleep 2
  done
done

# Warm up through nginx (JIT, connection pools) and let it put any replica it marked down back in rotation:
# 20 requests in a row must all reach the API.
for i in $(seq 1 30); do
  ok=0
  for _ in $(seq 1 20); do
    [ "$(curl -s -o /dev/null -w '%{http_code}' http://localhost/api/products || true)" = "401" ] && ok=$((ok + 1))
  done
  if [ "$ok" = 20 ]; then echo "stack is up and warm"; exit 0; fi
  sleep 2
done
echo "nginx still fails some API requests"; "${compose[@]}" logs --tail=40 nginx
exit 1
