#!/bin/sh
set -eu

# Restrict the public identifier before embedding it in JavaScript.
environment_id="${LAB_CONSOLE_ENVIRONMENT_ID:-}"
case "$environment_id" in
  ''|*[!A-Za-z0-9._-]*|[._-]*) environment_id='' ;;
esac
if [ "${#environment_id}" -gt 80 ]; then environment_id=''; fi
printf 'window.LAB_DEPLOYMENT = {"environmentId":"%s"};\n' "$environment_id" > /usr/share/nginx/html/deployment.js
