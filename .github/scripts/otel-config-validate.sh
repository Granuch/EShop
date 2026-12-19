#!/usr/bin/env bash
# Validates the shared OpenTelemetry Collector config with every collector image the repo pins.
#
# infrastructure/otel-collector/otel-collector-config.yml is used by docker-compose.yml and by deploy/ (as the
# otel-collector-config ConfigMap), and the two may pin different collector versions. Collector minors remove and
# rename config keys (0.167 rejects `resource_to_telemetry_conversion`), and CI never starts the collector, so without
# this check a Dependabot image bump that breaks the config shows up only as a crash-looping collector in production.
#
# Usage: bash .github/scripts/otel-config-validate.sh   (from the repo root; needs Docker)
set -euo pipefail

config=infrastructure/otel-collector/otel-collector-config.yml
image=otel/opentelemetry-collector-contrib

mapfile -t tags < <(grep -rhoE "${image}:[^[:space:]\"']+" docker-compose.yml deploy | sed "s#^${image}:##" | sort -u)
if [ "${#tags[@]}" -eq 0 ]; then
  echo "::error::no ${image} image found in docker-compose.yml or deploy/"
  exit 1
fi

failed=0
for tag in "${tags[@]}"; do
  echo "Validating ${config} with ${image}:${tag}"
  if ! docker run --rm -v "$PWD/${config}:/etc/otelcol/config.yml:ro" "${image}:${tag}" \
      validate --config=/etc/otelcol/config.yml; then
    echo "::error file=${config}::collector ${tag} rejects ${config}"
    failed=1
  fi
done
exit "$failed"
