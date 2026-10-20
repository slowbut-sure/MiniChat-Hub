#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/../.."
container="minichat-e2e-$(openssl rand -hex 12)"
api_pid=''
cleanup() {
  if [[ -n "$api_pid" ]]; then kill "$api_pid" 2>/dev/null || true; wait "$api_pid" 2>/dev/null || true; fi
  docker rm --force --volumes "$container" >/dev/null 2>&1 || true
}
trap cleanup EXIT
export POSTGRES_PASSWORD="$(openssl rand -base64 32)"
export Jwt__SigningKeyBase64="$(openssl rand -base64 32)"
docker run --detach --name "$container" --env POSTGRES_PASSWORD --env POSTGRES_USER=minichat --env POSTGRES_DB=minichat_test --publish 127.0.0.1::5432 postgres:18.3-bookworm >/dev/null
port=$(docker inspect --format '{{(index (index .NetworkSettings.Ports "5432/tcp") 0).HostPort}}' "$container")
deadline=$((SECONDS + 60))
until docker exec "$container" pg_isready -U minichat -d minichat_test >/dev/null 2>&1; do
  if (( SECONDS >= deadline )); then echo 'PostgreSQL readiness timed out' >&2; exit 1; fi
  sleep 1 # Poll a readiness condition, not a race-masking test delay.
done
export ConnectionStrings__MiniChat="Host=127.0.0.1;Port=$port;Database=minichat_test;Username=minichat;Password=$POSTGRES_PASSWORD"
export Cors__AllowedOrigins__0=http://localhost:5174
export ASPNETCORE_ENVIRONMENT=Development
export ASPNETCORE_URLS=http://127.0.0.1:5089
export API_PROXY_TARGET="$ASPNETCORE_URLS"
export VITE_API_BASE_URL=''
dotnet tool restore
dotnet restore backend/MiniChat.slnx --locked-mode
dotnet build backend/MiniChat.slnx -c Release --no-restore
dotnet ef database update --project backend/src/MiniChat.Infrastructure --startup-project backend/src/MiniChat.Infrastructure --configuration Release --no-build
(
  cd backend/src/MiniChat.Api
  exec dotnet bin/Release/net10.0/MiniChat.Api.dll
) >/dev/null 2>&1 &
api_pid=$!
deadline=$((SECONDS + 60))
until curl --silent --fail --max-time 2 "$ASPNETCORE_URLS/health/ready" >/dev/null; do
  if ! kill -0 "$api_pid" 2>/dev/null; then echo 'Backend process exited' >&2; exit 1; fi
  if (( SECONDS >= deadline )); then echo 'Backend readiness timed out' >&2; exit 1; fi
  sleep 1
done
cd frontend
npm exec playwright -- test
