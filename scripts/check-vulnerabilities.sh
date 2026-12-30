#!/bin/sh
# "dotnet list package" exits with 0 even when it finds something, so read its report instead.
set -eu
cd "$(dirname "$0")/.."
report=$(dotnet list BankApp.slnx package --vulnerable --include-transitive)
echo "$report"
case "$report" in
    *"has the following vulnerable packages"*) exit 1 ;;
esac
