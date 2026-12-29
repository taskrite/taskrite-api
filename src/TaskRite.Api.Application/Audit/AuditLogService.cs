using System.Text.Json;
using TaskRite.Api.Application.Audit.Models;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Interfaces;

namespace TaskRite.Api.Application.Audit;

public sealed class AuditLogService : IAuditLogService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly IAuditLogRepository _repository;
    private readonly ICurrentUserService _currentUser;
    private readonly IAuditRequestContext _requestContext;

    public AuditLogService(IAuditLogRepository repository, ICurrentUserService currentUser, IAuditRequestContext requestContext)
    {
        _repository = repository;
        _currentUser = currentUser;
        _requestContext = requestContext;
    }

    public async Task RecordAsync(AuditLogEntryRequest request, CancellationToken cancellationToken = default)
    {
        if (!_currentUser.IsAuthenticated)
            throw new UnauthorizedAccessException("Audit actor is missing.");
        if (request.ProductId <= 0)
            throw new InvalidOperationException("Audit product id is required.");
        if (string.IsNullOrWhiteSpace(request.Action))
            throw new InvalidOperationException("Audit action is required.");
        if (string.IsNullOrWhiteSpace(request.EntityType))
            throw new InvalidOperationException("Audit entity type is required.");

        var actor = await _repository.GetUserSnapshotAsync(_currentUser.UserId, cancellationToken);
        var context = _requestContext.GetCurrent();

        var record = new AuditLogRecord
        {
            ProductId = request.ProductId,
            DepartmentId = request.DepartmentId,
            ActorUserId = actor.UserId,
            ActorDisplayNameSnapshot = actor.DisplayName,
            ActorUsernameSnapshot = actor.Username,
            ActorEmailSnapshot = actor.Email,
            Action = request.Action,
            EntityType = request.EntityType,
            EntityId = request.EntityId,
            EntityDisplayName = request.EntityDisplayName,
            TargetUserId = request.TargetUserId,
            TargetDisplayNameSnapshot = request.TargetDisplayNameSnapshot,
            Description = request.Description,
            OldValuesJson = SerializeOrNull(RedactDictionary(request.OldValues)),
            NewValuesJson = SerializeOrNull(RedactDictionary(request.NewValues)),
            ChangedFieldsJson = SerializeOrNull(request.ChangedFields?.ToArray()),
            MetadataJson = SerializeOrNull(RedactDictionary(request.Metadata)),
            IpAddress = context.IpAddress,
            UserAgent = context.UserAgent,
            CorrelationId = context.CorrelationId,
            RequestId = context.RequestId,
            Source = "Backend",
            Severity = NormalizeSeverity(request.Severity),
            IsSuccess = request.IsSuccess,
            FailureReason = RedactScalar(request.FailureReason)
        };

        await _repository.InsertAsync(record, cancellationToken);
    }

    public async Task<OperationResult<PagedAuditLogResultDto>> GetProductAuditLogsAsync(ProductAuditLogQuery query, CancellationToken cancellationToken = default)
    {
        if (!_currentUser.IsAuthenticated)
            return OperationResult<PagedAuditLogResultDto>.Unauthorized();
        if (query.ProductId <= 0)
            return OperationResult<PagedAuditLogResultDto>.Validation("ProductId is required");

        if (!await _repository.CanViewProductAuditAsync(query.ProductId, _currentUser.UserId, cancellationToken))
        {
            return OperationResult<PagedAuditLogResultDto>.Forbidden("You do not have access to audit logs");
        }

        return OperationResult<PagedAuditLogResultDto>.Success(await _repository.GetProductAuditLogsAsync(query, cancellationToken));
    }

    public async Task<OperationResult<PagedAuditLogResultDto>> GetDepartmentAuditLogsAsync(ProductAuditLogQuery query, CancellationToken cancellationToken = default)
    {
        if (!_currentUser.IsAuthenticated)
            return OperationResult<PagedAuditLogResultDto>.Unauthorized();
        if (query.ProductId <= 0 || !query.DepartmentId.HasValue || query.DepartmentId <= 0)
            return OperationResult<PagedAuditLogResultDto>.Validation("Invalid department audit request");

        if (!await _repository.CanViewDepartmentAuditAsync(query.ProductId, query.DepartmentId.Value, _currentUser.UserId, cancellationToken))
        {
            return OperationResult<PagedAuditLogResultDto>.Forbidden("You do not have access to audit logs");
        }

        return OperationResult<PagedAuditLogResultDto>.Success(await _repository.GetDepartmentAuditLogsAsync(query, cancellationToken));
    }

    public async Task<OperationResult<ProductAuditLogDetailDto>> GetAuditLogDetailAsync(int productId, long auditLogId, CancellationToken cancellationToken = default)
    {
        if (!_currentUser.IsAuthenticated)
            return OperationResult<ProductAuditLogDetailDto>.Unauthorized();
        if (productId <= 0 || auditLogId <= 0)
            return OperationResult<ProductAuditLogDetailDto>.Validation("Invalid audit request");

        if (!await _repository.CanViewProductAuditAsync(productId, _currentUser.UserId, cancellationToken))
        {
            return OperationResult<ProductAuditLogDetailDto>.Forbidden("You do not have access to audit logs");
        }

        var detail = await _repository.GetAuditLogDetailAsync(productId, auditLogId, cancellationToken);
        return detail == null
            ? OperationResult<ProductAuditLogDetailDto>.NotFound("Audit record not found")
            : OperationResult<ProductAuditLogDetailDto>.Success(detail);
    }

    public async Task<OperationResult<ProductAuditLogDetailDto>> GetDepartmentAuditLogDetailAsync(int productId, int departmentId, long auditLogId, CancellationToken cancellationToken = default)
    {
        if (!_currentUser.IsAuthenticated)
            return OperationResult<ProductAuditLogDetailDto>.Unauthorized();
        if (productId <= 0 || departmentId <= 0 || auditLogId <= 0)
            return OperationResult<ProductAuditLogDetailDto>.Validation("Invalid audit request");

        if (!await _repository.CanViewDepartmentAuditAsync(productId, departmentId, _currentUser.UserId, cancellationToken))
        {
            return OperationResult<ProductAuditLogDetailDto>.Forbidden("You do not have access to audit logs");
        }

        var detail = await _repository.GetDepartmentAuditLogDetailAsync(productId, departmentId, auditLogId, cancellationToken);
        return detail == null
            ? OperationResult<ProductAuditLogDetailDto>.NotFound("Audit record not found")
            : OperationResult<ProductAuditLogDetailDto>.Success(detail);
    }

    private static string NormalizeSeverity(string? severity)
    {
        if (string.Equals(severity, AuditSeverities.Critical, StringComparison.OrdinalIgnoreCase))
            return AuditSeverities.Critical;

        if (string.Equals(severity, AuditSeverities.Warning, StringComparison.OrdinalIgnoreCase))
            return AuditSeverities.Warning;

        return AuditSeverities.Info;
    }

    private static string? SerializeOrNull<T>(T? value)
    {
        return value == null ? null : JsonSerializer.Serialize(value, JsonOptions);
    }

    private static IDictionary<string, object?>? RedactDictionary(IDictionary<string, object?>? values)
    {
        if (values == null)
            return null;
        return values.ToDictionary(pair => pair.Key, pair => IsSensitiveField(pair.Key) ? "[REDACTED]" : RedactValue(pair.Value), StringComparer.OrdinalIgnoreCase);
    }

    private static object? RedactValue(object? value)
    {
        return value is string text ? RedactScalar(text) : value;
    }

    private static string? RedactScalar(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return value;
        return LooksLikeSensitiveValue(value) ? "[REDACTED]" : value;
    }

    private static bool IsSensitiveField(string key)
    {
        var normalized = key.Replace("_", "", StringComparison.Ordinal).Replace("-", "", StringComparison.Ordinal).ToLowerInvariant();
        return normalized.Contains("token")
            || normalized == "code"
            || normalized.Contains("otp")
            || normalized.Contains("verifier")
            || normalized.Contains("password")
            || normalized.Contains("apikey")
            || normalized.Contains("secret")
            || normalized.Contains("authorization")
            || normalized.Contains("cookie")
            || normalized.Contains("connectionstring");
    }

    private static bool LooksLikeSensitiveValue(string value)
    {
        return value.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
            || value.StartsWith("glpat-", StringComparison.OrdinalIgnoreCase);
    }
}

