using System.Data.Common;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dapper;
using TaskRite.Api.Application.Chat;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Common.Sql;
using TaskRite.Api.Infrastructure.Messaging;

namespace TaskRite.Api.Infrastructure.Chat;

public sealed partial class ChatMutationRepository
{
    private const int MaxBodyLength = 500;
    // Distinct @names resolved per message; keeps the IN list far below SQL Server's parameter limit.
    private const int MaxMentionLookups = 200;
    private static readonly TimeSpan SendLockTimeout = TimeSpan.FromSeconds(5);
    // ProductMembershipAccess.EligibleMemberPredicate evaluated for each candidate row rather than one @UserId.
    private static readonly string MentionEligibility = ProductMembershipAccess.EligibleMemberPredicate.Replace("@UserId", "u.ID", StringComparison.Ordinal);

    public async Task<DurableChatResult> CreateOrReplayMessageAsync(int groupId, int userId, string body,
        int? replyId, string key, CancellationToken cancellationToken = default)
    {
        var keyBytes = DurableChatProtocol.KeyBytes(key);
        if (string.IsNullOrWhiteSpace(body) || body.Length > MaxBodyLength)
            throw new DurableChatException(400, "chat_body_invalid");
        try
        {
            await using var connection = await OpenAsync(cancellationToken);
            if (!await DurableChatCapability.IsAvailableAsync(connection, cancellationToken))
                throw new DurableChatException(503, "chat_schema_unavailable");
            await using var transaction = await connection.BeginLockingTransactionAsync(cancellationToken);
            // The key may be new, so there is no row to lock: one sender's messages to a group are saved one after the other.
            if (!await transaction.LockAsync($"TaskRite:ChatSend:{groupId}:{userId}", SendLockTimeout, cancellationToken))
                throw new DurableChatException(503, "chat_store_unavailable");
            var send = await AuthorizeSendAsync(connection, transaction, groupId, userId, cancellationToken);
            var outboxCaptured = NotificationOutboxStore.Enabled(_outboxConfiguration);
            if (outboxCaptured)
                await NotificationOutboxSchema.RequireAsync(connection, transaction, cancellationToken);

            var intent = await FindIntentAsync(send, keyBytes);
            var fileId = ParseFile(body);
            var result = intent is null
                ? await InsertAsync(send, keyBytes, body, replyId, fileId, outboxCaptured)
                : await ReplayAsync(send, intent, body, replyId, fileId, outboxCaptured);
            await transaction.CommitAsync(cancellationToken);
            return result;
        }
        catch (DbException)
        {
            throw new DurableChatException(503, "chat_store_unavailable");
        }
    }

    // Shared/range locks retain current eligibility until commit; no cached authorization.
    private static async Task<DurableSend> AuthorizeSendAsync(
        DbConnection connection, DbTransaction transaction, int groupId, int userId, CancellationToken cancellationToken)
    {
        await HoldSendRightsAsync(connection, transaction, groupId, userId, cancellationToken);
        var scope = await connection.QuerySingleOrDefaultAsync<Scope>(DurableCommand(@"
SELECT p.AccountId,p.ID AS ProductId FROM dbo.ChatGroups g
JOIN dbo.Products p ON p.ID=g.ProductId
JOIN dbo.Users u ON u.ID=@UserId
WHERE g.Id=@GroupId AND g.IsActive=1 AND u.Is_Delete=0 AND u.Is_Active=1
AND p.AccountId IS NOT NULL AND p.AccountId>0
AND EXISTS(SELECT 1 FROM dbo.ChatGroupMembers m WHERE m.GroupId=g.Id AND m.UserId=@UserId)
AND " + ProductMembershipAccess.EligibleMemberPredicate, new { GroupId = groupId, UserId = userId }, transaction, cancellationToken))
            ?? throw new DurableChatException(403, "chat_forbidden");
        return new DurableSend(connection, transaction, scope.AccountId, scope.ProductId, groupId, userId, cancellationToken);
    }

    private static Task<Intent?> FindIntentAsync(DurableSend send, byte[] keyBytes)
        => send.Connection.QuerySingleOrDefaultAsync<Intent>(send.Command($@"
SELECT MessageId,PayloadHash,MentionUserIdsJson,FingerprintVersion FROM dbo.ChatMessageIntentsV1{send.Dialect.Hint("UPDLOCK,HOLDLOCK")}
WHERE AccountId=@AccountId AND ProductId=@ProductId AND GroupId=@GroupId AND SenderId=@SenderId AND ClientMessageKey=@Key{send.Dialect.ForShare()}",
            new { send.AccountId, send.ProductId, send.GroupId, send.SenderId, Key = keyBytes }));

    /// <summary>Answers a repeated key with the message it created, provided the content is the same.</summary>
    private static async Task<DurableChatResult> ReplayAsync(
        DurableSend send, Intent intent, string body, int? replyId, int? fileId, bool outboxCaptured)
    {
        var mentions = ReadMentions(intent);
        if (intent.FingerprintVersion != 1)
            throw new DurableChatException(503, "chat_intent_invalid");
        if (!CryptographicOperations.FixedTimeEquals(intent.PayloadHash, DurableChatProtocol.Fingerprint(body, replyId, fileId, mentions)))
            throw new DurableChatException(409, "chat_payload_conflict");
        if (!await send.Connection.ExecuteScalarAsync<bool>(send.Command(
            $"SELECT CAST(CASE WHEN EXISTS(SELECT 1 FROM dbo.ChatMessages WHERE Id=@Id AND GroupId=@GroupId AND UserId=@UserId{send.Dialect.ForShare()}) THEN 1 ELSE 0 END AS bit)",
            new { Id = intent.MessageId, send.GroupId, UserId = send.SenderId })))
            throw new DurableChatException(410, "chat_message_gone");
        if (outboxCaptured)
            await RequireReplayIntentAsync(send, intent.MessageId, mentions);
        return new(intent.MessageId, true, mentions, outboxCaptured);
    }

    private static int[] ReadMentions(Intent intent)
    {
        try
        {
            return JsonSerializer.Deserialize<int[]>(intent.MentionUserIdsJson) ?? throw new JsonException();
        }
        catch (JsonException)
        {
            throw new DurableChatException(503, "chat_intent_invalid");
        }
    }

    private static async Task<DurableChatResult> InsertAsync(
        DurableSend send, byte[] keyBytes, string body, int? replyId, int? fileId, bool outboxCaptured)
    {
        if (replyId.HasValue && !await send.Connection.ExecuteScalarAsync<bool>(send.Command(
            $"SELECT CAST(CASE WHEN EXISTS(SELECT 1 FROM dbo.ChatMessages WHERE Id=@Id AND GroupId=@GroupId{send.Dialect.ForShare()}) THEN 1 ELSE 0 END AS bit)",
            new { Id = replyId, send.GroupId })))
            throw new DurableChatException(400, "chat_reply_invalid");
        var mentionIds = fileId.HasValue ? [] : await FindMentionedMembersAsync(send, body);
        // The fingerprint covers what the client sent, not the server's own description of the file.
        var hash = DurableChatProtocol.Fingerprint(body, replyId, fileId, mentionIds);
        if (fileId.HasValue)
            body = await DescribeFileAsync(send, fileId.Value);

        var messageId = await send.Connection.ExecuteScalarAsync<int>(send.Command($@"
INSERT INTO dbo.ChatMessages(GroupId,UserId,Message,SentAt,ReplyToMessageId)
VALUES(@GroupId,@UserId,@Body,{TurkeySqlTime.Now},@ReplyId){send.Dialect.ReturnIdentity()}", new { send.GroupId, UserId = send.SenderId, Body = body, ReplyId = replyId }));
        var mentionIdsJson = JsonSerializer.Serialize(mentionIds);
        if (mentionIds.Length > 0)
            await send.Connection.ExecuteAsync(send.Command($@"
INSERT INTO dbo.ChatMessageMentions(MessageId,UserId,CreatedAt)
SELECT @MessageId, j.value, {TurkeySqlTime.Now}
FROM {send.Dialect.JsonNumbers("@UserIds")} AS j", new { MessageId = messageId, UserIds = mentionIdsJson }));
        if (fileId.HasValue)
            await send.Connection.ExecuteAsync(send.Command("INSERT INTO dbo.ChatMessageAttachmentLinksV1(MessageId,FileId) VALUES(@MessageId,@FileId)", new { MessageId = messageId, FileId = fileId }));
        await send.Connection.ExecuteAsync(send.Command(@"
INSERT INTO dbo.ChatMessageIntentsV1(AccountId,ProductId,GroupId,SenderId,ClientMessageKey,FingerprintVersion,PayloadHash,MessageId,MentionUserIdsJson,CreatedAt)
VALUES(@AccountId,@ProductId,@GroupId,@SenderId,@Key,1,@Hash,@MessageId,@Mentions,SYSUTCDATETIME())",
            new { send.AccountId, send.ProductId, send.GroupId, send.SenderId, Key = keyBytes, Hash = hash, MessageId = messageId, Mentions = mentionIdsJson }));
        if (outboxCaptured)
            await AppendMentionIntentAsync(send, messageId, mentionIds);
        return new(messageId, false, mentionIds, outboxCaptured);
    }

    /// <summary>The ids, in ascending order, of the group members, other than the sender, whom the message names with @username.</summary>
    private static async Task<int[]> FindMentionedMembersAsync(DurableSend send, string body)
    {
        var usernames = Regex.Matches(body, @"@(\w+)").Select(match => match.Groups[1].Value)
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(MaxMentionLookups).ToList();
        if (usernames.Count == 0)
            return [];
        // A membership cannot end before the message that relies on it is saved.
        // One set-based read: active users named in the message who are in this group and are
        // eligible members of its product (the same rule ProductMembershipAccess.HasAccessAsync applies).
        var found = await send.Connection.QueryAsync<int>(send.Command(@"
SELECT u.ID FROM dbo.Users u
INNER JOIN dbo.Products p ON p.ID=@ProductId
INNER JOIN dbo.ChatGroupMembers m ON m.GroupId=@GroupId AND m.UserId=u.ID
WHERE u.Username IN @Usernames AND u.ID<>@SenderId AND u.Is_Delete=0 AND u.Is_Active=1
AND " + MentionEligibility + " ORDER BY m.Id" + send.Dialect.ForShare("m"), new { Usernames = usernames, send.SenderId, send.GroupId, send.ProductId }));
        return found.Distinct().Order().ToArray();
    }

    /// <summary>The message body for an attachment, from the stored file rather than from what the client claims about it.</summary>
    private static async Task<string> DescribeFileAsync(DurableSend send, int fileId)
    {
        var file = await send.Connection.QuerySingleOrDefaultAsync<FileReference>(send.Command($@"
SELECT ID AS Id,Original_Name AS OriginalName,Mime_Type AS MimeType,File_Size AS FileSize
FROM dbo.CDN_Files WHERE ID=@Id AND Product_ID=@ProductId AND Uploaded_By=@UserId
AND Module='chat' AND Entity_ID=@GroupId AND Is_Deleted=0{send.Dialect.ForShare()}", new { Id = fileId, send.ProductId, UserId = send.SenderId, send.GroupId }))
            ?? throw new DurableChatException(403, "chat_file_forbidden");
        return JsonSerializer.Serialize(new { type = "cdn_file", file = new { id = file.Id, originalName = file.OriginalName, mimeType = file.MimeType, fileSize = file.FileSize } });
    }

    private static int? ParseFile(string body)
    {
        if (!body.TrimStart().StartsWith('{'))
            return null;
        try
        {
            using var document = JsonDocument.Parse(body);
            if (!document.RootElement.TryGetProperty("type", out var kind) || kind.GetString() != "cdn_file")
                return null;
            if (!document.RootElement.TryGetProperty("file", out var file) || !file.TryGetProperty("id", out var id) || !id.TryGetInt32(out var value) || value <= 0)
                throw new DurableChatException(400, "chat_file_invalid");
            return value;
        }
        catch (JsonException)
        {
            return null;
        }
        catch (InvalidOperationException)
        {
            throw new DurableChatException(400, "chat_file_invalid");
        }
    }

    private static CommandDefinition DurableCommand(string sql, object args, DbTransaction transaction, CancellationToken cancellationToken)
        => new(sql, args, transaction, commandTimeout: 5, cancellationToken: cancellationToken);

    /// <summary>One authorized send: its transaction and the tenant scope read inside it.</summary>
    private sealed record DurableSend(DbConnection Connection, DbTransaction Transaction,
        int AccountId, int ProductId, int GroupId, int SenderId, CancellationToken CancellationToken)
    {
        public SqlDialect Dialect => Connection.Dialect();

        public CommandDefinition Command(string sql, object args) => DurableCommand(sql, args, Transaction, CancellationToken);
    }

    private sealed record Scope(int AccountId, int ProductId);
    private sealed record Intent(int MessageId, byte[] PayloadHash, string MentionUserIdsJson, int FingerprintVersion);
    private sealed record FileReference(int Id, string OriginalName, string MimeType, long FileSize);
}
