#!/usr/bin/env bash
set -euo pipefail

repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
env_file="${REDIS_IRIS_ENV_FILE:-${repo_root}/.env.local}"

# Offline runs never read local credentials. Live runs source trusted shell config,
# matching the other sample runners; direct dotnet runs use only the environment.
for arg in "$@"; do
  if [[ "${arg}" == "--live" && -f "${env_file}" ]]; then
    set -a
    # shellcheck disable=SC1090
    source "${env_file}"
    set +a
    break
  fi
done

exec dotnet run --project "${repo_root}/samples/RedisIrisIntentRoutingHooks" -- "$@"
