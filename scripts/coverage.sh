#!/usr/bin/env bash
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "${SCRIPT_DIR}/.." && pwd)"
COVERAGE_DIR="${REPO_ROOT}/coverage"
MERGED_FILE="${COVERAGE_DIR}/coverage.json"

list_modules() {
  for dir in "${REPO_ROOT}"/tests/SpaceBattle.*.Tests; do
    [ -d "${dir}" ] || continue
    local base
    base="$(basename "${dir}")"
    base="${base#SpaceBattle.}"
    base="${base%.Tests}"
    echo "  - ${base}"
  done
}

usage() {
  local exit_code="${1:-0}"
  echo "Usage:"
  echo "  ./scripts/coverage.sh                  Run merged coverage for the entire solution"
  echo "  ./scripts/coverage.sh <Module>         Run coverage for a single module"
  echo ""
  echo "Discovered modules:"
  list_modules
  exit "${exit_code}"
}

mkdir -p "${COVERAGE_DIR}"

if [ $# -eq 0 ]; then
  rm -f "${MERGED_FILE}"
  cd "${REPO_ROOT}"
  dotnet test SpaceBattle.slnx \
    -p:CollectCoverage=true \
    -p:CoverletOutput=../../coverage/coverage.json \
    -p:MergeWith=../../coverage/coverage.json \
    -m:1
  exit $?
fi

case "${1}" in
  -h|--help)
    usage 0
    ;;
esac

RAW_MODULE="${1}"
MODULE_NAME="${RAW_MODULE#SpaceBattle.}"
MODULE_NAME="${MODULE_NAME%.Tests}"
MODULE_LOWER="$(printf '%s' "${MODULE_NAME}" | tr '[:upper:]' '[:lower:]')"

TEST_PROJECT=""
for dir in "${REPO_ROOT}"/tests/SpaceBattle.*.Tests; do
  [ -d "${dir}" ] || continue
  base="$(basename "${dir}")"
  short="${base#SpaceBattle.}"
  short="${short%.Tests}"
  short_lower="$(printf '%s' "${short}" | tr '[:upper:]' '[:lower:]')"
  if [ "${short_lower}" = "${MODULE_LOWER}" ]; then
    MODULE_NAME="${short}"
    TEST_PROJECT="tests/${base}/${base}.csproj"
    break
  fi
done

if [ -z "${TEST_PROJECT}" ] || [ ! -f "${REPO_ROOT}/${TEST_PROJECT}" ]; then
  echo "[ERROR] Unknown module: \"${RAW_MODULE}\"" >&2
  echo "" >&2
  usage 1
fi

MODULE_FILE="${COVERAGE_DIR}/${MODULE_NAME}.json"
rm -f "${MODULE_FILE}"

cd "${REPO_ROOT}"
if [ -d "${REPO_ROOT}/src/SpaceBattle.${MODULE_NAME}" ]; then
  dotnet test "${TEST_PROJECT}" \
    -p:CollectCoverage=true \
    "-p:CoverletOutput=../../coverage/${MODULE_NAME}.json" \
    "-p:Include=[SpaceBattle.${MODULE_NAME}]*"
else
  dotnet test "${TEST_PROJECT}" \
    -p:CollectCoverage=true \
    "-p:CoverletOutput=../../coverage/${MODULE_NAME}.json"
fi
