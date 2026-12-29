# Secrets and configuration

Runtime secrets must not live in `appsettings.json`.

## Production rules

Required production values:

- `Jwt__SecretKey`
- `ConnectionStrings__Default`
- `ConnectionStrings__Dashboard`
- `GitLab__TokenProtection__EncryptionKey`
- `Auth__LoginOtp__ActiveKeyId` and `Auth__LoginOtp__Keys__<id>`
- `Auth__RecoverySecrets__ActiveKeyId` and `Auth__RecoverySecrets__Keys__<id>`
- `AdminAuth__RequireMfa=true` and `AdminAuth__MfaSecretProtection__EncryptionKey`

When `Messaging__Provider=RabbitMQ`, this is also required:

- `Messaging__RabbitMQ__Password`

When `Billing__CheckoutUrl` is configured, this is also required:

- `Billing__PaymentCallbackSecret`

`GitLab__AllowUnsafeCertificateValidation=true` is blocked outside Development.

GitLab personal access tokens are protected at rest with AES-256-GCM using `GitLab__TokenProtection__EncryptionKey`. Keep the configured key available for restores and rolling deployments; if it is lost, rows already stored with the `enc:v1` marker cannot be decrypted. Legacy plaintext rows remain readable for compatibility until they are replaced or migrated.

## Environment variable mapping

.NET configuration maps double underscores to configuration sections:

```text
Jwt__SecretKey -> Jwt:SecretKey
ConnectionStrings__Default -> ConnectionStrings:Default
Messaging__RabbitMQ__Password -> Messaging:RabbitMQ:Password
Billing__PaymentCallbackSecret -> Billing:PaymentCallbackSecret
GitLab__TokenProtection__EncryptionKey -> GitLab:TokenProtection:EncryptionKey
```

Use `config/env.example` as a template only. Never put real credentials into it, `appsettings.json`, source control, or deployment artifacts intended for customers.
