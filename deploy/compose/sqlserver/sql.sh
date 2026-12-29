#!/bin/bash
# Opens a SQL prompt as administrator. A script, because PowerShell drops the quotes this needs on a command line.
SQLCMDPASSWORD="$(cat /secrets/database-admin)" exec /opt/mssql-tools18/bin/sqlcmd -C -I -S localhost -U sa -d TaskRite
