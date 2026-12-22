#!/usr/bin/env bash
set -euo pipefail

repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
env_file="${REDIS_IRIS_ENV_FILE:-${repo_root}/.env.local}"

# As with the other sample runners, this sources trusted shell configuration.
# Help works without credentials or a configuration file.
if [[ "$#" -gt 0 && "${1}" != "--help" && "${1}" != "-h" && -f "${env_file}" ]]; then
  set -a
  # shellcheck disable=SC1090
  source "${env_file}"
  set +a
fi

exec dotnet run --project "${repo_root}/samples/RedisIrisIntentRouting/RedisIrisIntentRouting.csproj" -- "$@"
