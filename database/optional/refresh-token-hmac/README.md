# Refresh tokens with a server key (optional, SQL Server only)

TaskRite never stores a refresh token itself, only a fingerprint of it. By default this is a SHA-256 hash. With these scripts and `Auth__RefreshTokens__Mode=HmacV1` it becomes an HMAC made with a key that only the API knows, and a trigger refuses every fingerprint that was made without it. A new installation works without any of this.

The migrator does not run these scripts, because they sign everyone out and need decisions from you.

## Before you start

- Try the whole procedure on a copy of the database, and back up the real one.
- Create a key of exactly 32 random bytes, for example with `openssl rand -base64 32`. Keep it out of the repository and store its backup apart from the database backups. It must not be a key that is already used for something else.
- Choose an id for the key, for example `v1`: at most 24 characters from `a-z`, `0-9`, `_` and `-`. The id is not secret. The key itself never goes into the database.
- Stop every API process before step 02 and start them again only after step 07.
- Run each script on its own, in a new session without an open transaction. The account needs `VIEW DEFINITION`, and the right to change `dbo.RefreshTokens`.

The scripts that change something do nothing until you fill in the values at the top: `@ExpectedDatabase`, `@TestedOnACopy=1`, `@ApiStopped=1` and, where present, the values in the table. Each one runs in a transaction and changes nothing when a check fails. Do not remove a check to get past it.

## Steps

| Script | What it does | Also fill in |
|---|---|---|
| `00_check_schema.sql` | Shows the columns, indexes, triggers and foreign keys of `dbo.RefreshTokens`. | |
| `01_count_sessions.sql` | Counts the stored sessions. Note `UnrevokedShaRows`. `DuplicateGroups` and `UnknownRows` must be 0. | |
| `02_end_old_sessions.sql` | Ends all sessions in the old format; everyone has to sign in again. | `@ApproveRevoke=1`, `@ExpectedUnrevokedSha` = `UnrevokedShaRows` |
| `03_create_unique_index.sql` | Creates a unique index on `Token` when there is none. | |
| `04_create_policy.sql` | Creates `dbo.RefreshTokenStoragePolicy` and the trigger. | |
| `05_set_active_key.sql` | Stores the id of the key. | `@ActiveKeyId` |
| `06_require_hmac.sql` | Turns the trigger on. | `@ExpectedActiveKeyId` |
| `07_verify.sql` | `MetadataReady` and `RequireHmacWrites` must be 1, `UnrevokedLegacyShaRows` and `UnknownRows` 0. | `@ReviewedKeyId` |
| `08_delete_old_sessions.sql` | Optional: deletes the ended sessions of the old format. | `@ApproveDeleteRevokedSha=1`, `@ExpectedRevokedShaRows` |
| `09_drop_old_index.sql` | Optional: drops `IX_RefreshTokens_Token`, which the unique index replaces. | `@ApproveOldIndexDrop=1`, `@IndexDependenciesReviewed=1` |

Then start the API with the settings in [`deploy/refresh-token-hmac.env.example`](../../../deploy/refresh-token-hmac.env.example). All API processes need the same key and id. The API refuses to use refresh tokens when the table, the trigger or the id differs from what it expects.

The account the API uses needs `SELECT` on `dbo.RefreshTokenStoragePolicy` and `VIEW DEFINITION` on that table and on `dbo.RefreshTokens`.

## If something goes wrong

- A script that fails leaves the database as it was.
- After step 02 the ended sessions cannot come back; people sign in again.
- After step 06 the API works only in the `HmacV1` mode. To go back, restore the backup.
- Losing the key signs everyone out: create a new one and repeat the procedure on a restored or cleaned table. The scripts do not rotate keys.
