#!/usr/bin/env bash
# Smoke test for the Docker Compose stack: `docker compose up --build -d`, then run this.
# It checks the whole loop: simulator -> outbox -> Kafka -> simswap-api -> fraud-guard sign-in,
# then records a new SIM swap through the admin API and waits for sign-in to be blocked.
set -euo pipefail

FRAUD_GUARD=${FRAUD_GUARD:-http://localhost:5100}
SIMSWAP_API=${SIMSWAP_API:-http://localhost:5101}
PRODUCER=${PRODUCER:-http://localhost:5102}
KEYCLOAK=${KEYCLOAK:-http://localhost:8080}
PASSWORD=${DEMO_PASSWORD:-demo-password} # local-only demo value from docker-compose.yml
TIMEOUT=${TIMEOUT:-180}

deadline=$((SECONDS + TIMEOUT))

wait_for() { # description, command...
  local description=$1; shift
  until "$@"; do
    if ((SECONDS > deadline)); then
      echo "FAIL: timed out waiting for: $description" >&2
      exit 1
    fi
    sleep 2
  done
  echo "ok: $description"
}

ready() { curl -fs -o /dev/null "$1/health/ready"; }

login_status() { # phone number -> HTTP status of POST /api/v1/login
  curl -s -o /dev/null -w '%{http_code}' -H 'Content-Type: application/json' \
    -d "{\"phoneNumber\":\"$1\",\"password\":\"$PASSWORD\"}" "$FRAUD_GUARD/api/v1/login"
}

login_is() { [[ "$(login_status "$1")" == "$2" ]]; }

wait_for "fraud-guard ready" ready "$FRAUD_GUARD"
wait_for "simswap-api ready" ready "$SIMSWAP_API"
wait_for "sim-events-producer ready" ready "$PRODUCER"

# The simulator seeds the demo numbers' history; it reaches simswap-api through Kafka.
wait_for "+99999990002 (SIM swapped 2 hours ago) is blocked" login_is +99999990002 403
wait_for "+99999990001 (no recent swap) signs in" login_is +99999990001 200
wait_for "+99999990003 (swapped 10 days ago) signs in" login_is +99999990003 200

token=$(curl -fsS -d grant_type=client_credentials -d client_id=network-console \
  -d client_secret=local-only-network-console-secret --data-urlencode "scope=sim-events:write sim-swap:check" \
  "$KEYCLOAK/realms/simswap/protocol/openid-connect/token" | jq -r .access_token)

status=$(curl -s -o /dev/null -w '%{http_code}' -X POST "$PRODUCER/v1/sim-changes" \
  -H "Authorization: Bearer $token" -H 'Content-Type: application/json' \
  -H "Idempotency-Key: \"smoke-$(date +%s%N)\"" \
  -d '{"msisdn":"+99999990001","reason":"SIM_SWAP"}')
[[ "$status" == 201 ]] || { echo "FAIL: POST /v1/sim-changes returned $status" >&2; exit 1; }
echo "ok: recorded a SIM swap for +99999990001"

# Both ways a swap blocks sign-in: simswap-api's answer, and the event fraud-guard consumes itself.
swapped() { # phone number: simswap-api says its SIM changed in the last 24 hours
  curl -s "$SIMSWAP_API/sim-swap/v2/check" -H "Authorization: Bearer $token" -H 'Content-Type: application/json' \
    -d "{\"phoneNumber\":\"$1\",\"maxAge\":24}" | grep -q '"swapped":true'
}
wait_for "simswap-api knows about the SIM swap" swapped +99999990001
wait_for "+99999990001 is blocked after its SIM swap" login_is +99999990001 403
echo "PASS"
