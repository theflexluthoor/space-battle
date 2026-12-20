#!/usr/bin/env bash
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "${SCRIPT_DIR}/.." && pwd)"
COVERAGE_DIR="${REPO_ROOT}/coverage"
MERGED_FILE="${COVERAGE_DIR}/coverage.json"

NO_BUILD_ARGS=()
if [ "${COVERAGE_NO_BUILD:-0}" = "1" ]; then
  NO_BUILD_ARGS=(--no-build)
fi

list_modules() {
  for dir in "${REPO_ROOT}"/tests/SpaceBattle.*.Tests; do
    [ -d "${dir}" ] || continue
    local base
    base="$(basename "${dir}")"
    [ -f "${dir}/${base}.csproj" ] || continue
    base="${base#SpaceBattle.}"
    base="${base%.Tests}"
    echo "  - ${base}"
  done
}

usage() {
  local exit_code="${1:-0}"
  if [ "${exit_code}" -ne 0 ]; then
    {
      echo "Usage:"
      echo "  ./scripts/coverage.sh                  Run merged Release coverage and 100% gate for the entire solution"
      echo "  ./scripts/coverage.sh <Module>         Run Release coverage and 100% gate for a single module"
      echo ""
      echo "Discovered modules:"
      list_modules
    } >&2
  else
    echo "Usage:"
    echo "  ./scripts/coverage.sh                  Run merged Release coverage and 100% gate for the entire solution"
    echo "  ./scripts/coverage.sh <Module>         Run Release coverage and 100% gate for a single module"
    echo ""
    echo "Discovered modules:"
    list_modules
  fi
  exit "${exit_code}"
}

verify_coverage() {
  local report_file="$1"
  local expected_single="${2:-}"

  python3 - "${report_file}" "${REPO_ROOT}" "${expected_single}" <<'PY'
import json
import math
import os
import sys

report_file, repo_root, expected_single = sys.argv[1], sys.argv[2], sys.argv[3]

if not os.path.isfile(report_file):
    print(f"[ERROR] Coverage report not found: {report_file}", file=sys.stderr)
    sys.exit(1)

with open(report_file, "r", encoding="utf-8") as f:
    data = json.load(f)

if not isinstance(data, dict) or not data:
    print("[ERROR] Coverage report is empty or contains no modules.", file=sys.stderr)
    sys.exit(1)

rows = []
failed = []
present = set()

for module_name in sorted(data.keys()):
    files = data[module_name]
    total_lines = covered_lines = 0
    total_branches = covered_branches = 0

    for classes in files.values():
        for methods in classes.values():
            for method_data in methods.values():
                for hits in method_data.get("Lines", {}).values():
                    total_lines += 1
                    if hits > 0:
                        covered_lines += 1
                for branch in method_data.get("Branches", []):
                    total_branches += 1
                    if branch.get("Hits", 0) > 0:
                        covered_branches += 1

    line_pct = 100.0 if total_lines == 0 else math.floor((covered_lines * 1000.0) / total_lines) / 10.0
    branch_pct = 100.0 if total_branches == 0 else math.floor((covered_branches * 1000.0) / total_branches) / 10.0
    short_name = module_name.removesuffix(".dll")
    present.add(short_name)
    rows.append((short_name, line_pct, covered_lines, total_lines, branch_pct, covered_branches, total_branches))

    if covered_lines < total_lines or covered_branches < total_branches:
        failed.append(
            f"{short_name} (Line: {line_pct:.1f}% {covered_lines}/{total_lines}, "
            f"Branch: {branch_pct:.1f}% {covered_branches}/{total_branches})"
        )

if expected_single:
    if expected_single not in present:
        failed.append(f"{expected_single} (missing from coverage report)")
else:
    # SpaceBattle.App is the interactive host / composition root (excluded from the 100% domain coverage gate).
    excluded_modules = {"SpaceBattle.App"}
    src_dir = os.path.join(repo_root, "src")
    expected_modules = sorted(
        entry
        for entry in os.listdir(src_dir)
        if entry.startswith("SpaceBattle.")
        and os.path.isfile(os.path.join(src_dir, entry, f"{entry}.csproj"))
        and entry not in excluded_modules
    )
    for mod in expected_modules:
        if mod not in present:
            failed.append(f"{mod} (missing from coverage report)")

lines_out = [
    "## Code Coverage Summary",
    "",
    "| Module | Line | Branch |",
    "|---|---:|---:|",
]
for name, lp, cl, tl, bp, cb, tb in rows:
    note = " _(placeholder)_" if tl == 0 else ""
    lines_out.append(f"| `{name}`{note} | {lp:.1f}% ({cl}/{tl}) | {bp:.1f}% ({cb}/{tb}) |")

report = "\n".join(lines_out)
print(report)

summary_path = os.environ.get("GITHUB_STEP_SUMMARY")
if summary_path:
    with open(summary_path, "a", encoding="utf-8") as sf:
        sf.write(report + "\n")

if failed:
    print("\n[ERROR] 100% coverage gate failed:", ", ".join(failed), file=sys.stderr)
    sys.exit(1)

print("[OK] 100% Line & Branch coverage verified.")
PY
}

if [ $# -eq 0 ]; then
  mkdir -p "${COVERAGE_DIR}"
  rm -f "${MERGED_FILE}"
  cd "${REPO_ROOT}"
  dotnet test SpaceBattle.slnx \
    --configuration Release \
    ${NO_BUILD_ARGS[@]+"${NO_BUILD_ARGS[@]}"} \
    -p:CollectCoverage=true \
    "-p:CoverletOutput=${MERGED_FILE}" \
    "-p:MergeWith=${MERGED_FILE}" \
    "-p:Include=[SpaceBattle.*]*" \
    "-p:Exclude=[SpaceBattle.*.Tests]*%2c[SpaceBattle.App]*" \
    -m:1
  verify_coverage "${MERGED_FILE}" ""
  exit 0
fi

case "${1}" in
  -h|--help)
    usage 0
    ;;
esac

RAW_MODULE="${1}"
MODULE_LOWER="$(printf '%s' "${RAW_MODULE}" | tr '[:upper:]' '[:lower:]')"
MODULE_LOWER="${MODULE_LOWER#spacebattle.}"
MODULE_LOWER="${MODULE_LOWER%.tests}"

MODULE_NAME=""
TEST_PROJECT=""
for dir in "${REPO_ROOT}"/tests/SpaceBattle.*.Tests; do
  [ -d "${dir}" ] || continue
  base="$(basename "${dir}")"
  [ -f "${dir}/${base}.csproj" ] || continue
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

cd "${REPO_ROOT}"
if [ -f "${REPO_ROOT}/src/SpaceBattle.${MODULE_NAME}/SpaceBattle.${MODULE_NAME}.csproj" ]; then
  mkdir -p "${COVERAGE_DIR}"
  MODULE_FILE="${COVERAGE_DIR}/${MODULE_NAME}.json"
  rm -f "${MODULE_FILE}"
  dotnet test "${TEST_PROJECT}" \
    --configuration Release \
    ${NO_BUILD_ARGS[@]+"${NO_BUILD_ARGS[@]}"} \
    -p:CollectCoverage=true \
    "-p:CoverletOutput=${MODULE_FILE}" \
    "-p:Include=[SpaceBattle.${MODULE_NAME}]*" \
    "-p:Exclude=[SpaceBattle.*.Tests]*"
  verify_coverage "${MODULE_FILE}" "SpaceBattle.${MODULE_NAME}"
else
  echo "[INFO] Module \"${MODULE_NAME}\" has no production project under src/; running tests without code coverage."
  dotnet test "${TEST_PROJECT}" --configuration Release ${NO_BUILD_ARGS[@]+"${NO_BUILD_ARGS[@]}"}
fi
