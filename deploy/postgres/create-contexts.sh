#!/bin/sh
set -eu
for context in access clinical revenue identity; do
  if [ "$(psql -Atqc "SELECT 1 FROM pg_database WHERE datname = '$context'")" != 1 ]; then
    psql -v ON_ERROR_STOP=1 -c "CREATE DATABASE $context"
  fi
done
