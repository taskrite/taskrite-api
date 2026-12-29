#!/usr/bin/env bash
# Creates the passwords and keys of one installation, and the connection settings for the database in DATABASE.
# Passwords and keys that exist are kept: data encrypted with a lost key cannot be read again.
set -euo pipefail
cd /secrets
umask 077

random_key() { head -c 32 /dev/urandom | base64 -w 0; }
# SQL Server wants upper case, lower case and digits. Only letters and digits, so it needs no quoting anywhere.
random_password() { printf 'Tr1%s' "$(head -c 48 /dev/urandom | base64 -w 0 | tr -d '+/=' | cut -c 1-32)"; }

# create <file> <owner>: writes standard input to a new file. The rename makes a half-written file impossible.
create() {
    cat > "$1.new"
    chown "$2" "$1.new"
    chmod 0400 "$1.new"
    mv "$1.new" "$1"
}

case "$DATABASE" in
    sqlserver)
        database_user=10001 # the user of the SQL Server image
        server='Server=database;Database=TaskRite;Encrypt=True;TrustServerCertificate=True'
        admin='User ID=sa' ;;
    postgresql)
        database_user=70 # the user of the PostgreSQL image
        server='Host=database;Database=taskrite;GSS Encryption Mode=Disable'
        admin='Username=postgres' ;;
    *)
        echo 'TASKRITE_DATABASE must be "sqlserver" or "postgresql".' >&2
        exit 1 ;;
esac

[ -s database-admin ] || random_password | create database-admin "$database_user"
[ -s database-api ] || random_password | create database-api "$database_user"
chown "$database_user" database-admin database-api

# Not for the user of the API, which has its own login.
create migrate.env root <<END
ConnectionStrings__Default='$server;$admin;Password=$(cat database-admin)'
END

create api.env "$APP_UID" <<END
ConnectionStrings__Default='$server;${admin%%=*}=taskrite;Password=$(cat database-api)'
ConnectionStrings__Dashboard='$server;${admin%%=*}=taskrite;Password=$(cat database-api)'
END

[ -s keys.env ] || create keys.env "$APP_UID" <<END
Jwt__SecretKey='$(random_key)'
GitLab__TokenProtection__EncryptionKey='$(random_key)'
Checkout__TaxIdentifier__EncryptionKey='$(random_key)'
Checkout__TaxIdentifier__LookupKey='$(random_key)'
Auth__LoginOtp__ActiveKeyId='v1'
Auth__LoginOtp__Keys__v1='$(random_key)'
Auth__RecoverySecrets__ActiveKeyId='v1'
Auth__RecoverySecrets__Keys__v1='$(random_key)'
AdminAuth__RequireMfa='true'
AdminAuth__MfaSecretProtection__EncryptionKeyId='v1'
AdminAuth__MfaSecretProtection__EncryptionKey='$(random_key)'
END
