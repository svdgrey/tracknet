#!/usr/bin/env bash
set -euo pipefail
cd /opt/tracknet
umask 077
mkdir -p demo-http
sudo -v
sudo bash gateway/start.sh --demo-http 2>&1 | tee demo-http/launch.log
