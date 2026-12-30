#!/bin/sh
# Creates .env with new random secrets. Leaves an existing .env alone.
set -eu
cd "$(dirname "$0")/.."

if [ -e .env ]; then
    echo ".env already exists; nothing changed."
    exit 0
fi

random() { openssl rand -hex 32; }
password=$(random)
umask 077 # Only you can read the file.
sed -e "s|^POSTGRES_PASSWORD=.*|POSTGRES_PASSWORD=$password|" \
    -e "s|^Jwt__Key=.*|Jwt__Key=$(random)|" \
    -e "s|^Pin__Pepper=.*|Pin__Pepper=$(random)|" \
    -e "s|^ConnectionStrings__Bank=.*|ConnectionStrings__Bank=\"Host=localhost;Port=5433;Database=bankapp;Username=bankapp;Password=$password\"|" \
    .env.example > .env
echo "Created .env. Next: docker compose up --build"
