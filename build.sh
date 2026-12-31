#!/bin/bash
# Testet und baut das Plugin ohne eigenes .NET, nur mit Docker. Das ZIP liegt danach in dist/.
cd "$(dirname "$0")" && docker run --rm -v "$PWD:/w" -e DOTNET_CLI_TELEMETRY_OPTOUT=1 -e DOTNET_NOLOGO=1 mcr.microsoft.com/dotnet/sdk:10.0 sh -c '
  set -e
  mkdir /b && cp -r /w/src /w/tests /b && cd /b
  dotnet test tests -v quiet --logger "console;verbosity=minimal"
  dotnet publish src -c Release -v quiet
  mkdir -p /w/dist && cp -r dist/. /w/dist/'
