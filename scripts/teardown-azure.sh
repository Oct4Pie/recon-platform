#!/usr/bin/env bash
set -euo pipefail
if [[ $# != 2 || "$1" != --delete ]]; then
  echo "Usage: $0 --delete <recon-resource-group>" >&2
  exit 1
fi
group=$2
workload=$(az group show --name "$group" --query tags.workload --output tsv)
[[ "$workload" == recon-platform ]] || { echo "Resource group lacks workload=recon-platform." >&2; exit 1; }
az group delete --name "$group" --yes
