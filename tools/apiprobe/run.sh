#!/bin/bash
dotnet run -c Release --no-launch-profile 2>/dev/null "$@"
