#!/usr/bin/env bash
# CI helper: put every Compose container in one cgroup capped at $1 MiB with no swap,
# so the smoke test shows the stack fits what a small server leaves free. Prints the
# path of a Compose override file that sets cgroup_parent for every service.
set -euo pipefail
limit_mib=${1:?usage: limit-memory.sh <MiB> [compose files...]}; shift
if [[ "$(docker info --format '{{.CgroupDriver}}')" == systemd ]]; then
  parent=smalltest.slice
  printf '[Slice]\nMemoryMax=%sM\nMemorySwapMax=0\n' "$limit_mib" | sudo tee /etc/systemd/system/$parent > /dev/null
  sudo systemctl daemon-reload
  sudo systemctl start $parent
else
  parent=/smalltest
  sudo mkdir -p /sys/fs/cgroup/smalltest
  echo "+memory" | sudo tee /sys/fs/cgroup/cgroup.subtree_control > /dev/null
  echo "${limit_mib}M" | sudo tee /sys/fs/cgroup/smalltest/memory.max > /dev/null
  echo 0 | sudo tee /sys/fs/cgroup/smalltest/memory.swap.max > /dev/null
fi
override=$(mktemp --suffix=.yml)
echo "services:" > "$override"
for service in $(docker compose "$@" config --services); do
  printf '  %s:\n    cgroup_parent: %s\n' "$service" "$parent" >> "$override"
done
echo "$override"
