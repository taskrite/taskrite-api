using System.Data.Common;
using System.Globalization;
using System.Text.RegularExpressions;
using Dapper;
using TaskRite.Api.Application.Messaging;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Authorization;

// Existing server-owned Action_URL carries the product context on old and new inbox rows.
// Keep the same strict numeric representation in delivery and SQL reads. No client DTO
// or schema change is required; unbound known business notifications fail closed.
public static class NotificationRecipientAccess
{
    private static readonly Regex QueryScope = new(@"(?:\?|&)productId=([^&#]*)(?=&|#|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex PathScope = new(@"^/crm/products/([^/?#]+)(?:/|\?|#|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    public static bool RequiresProduct(string? icon, string? url) =>
        icon is "calendar-clock" or "task-assigned" or "task-unassigned" or "@" or "delivery-followup"
        || QueryScope.IsMatch(url ?? "") || PathScope.IsMatch(url ?? "");

    public static int? ProductId(string? url)
    {
        if (string.IsNullOrEmpty(url))
            return null;
        var values = QueryScope.Matches(url).Select(m => m.Groups[1].Value).ToList();
        var path = PathScope.Match(url);
        if (path.Success)
            values.Add(path.Groups[1].Value);
        if (values.Count == 0)
            return null;
        int? result = null;
        foreach (var value in values)
        {
            if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id <= 0 ||
                result.HasValue && result.Value != id)
                return null;
            result = id;
        }
        return result;
    }

    // Bind explicit server scope before storing/pushing; preserve the existing destination.
    public static string BindProduct(string? url, int productId)
    {
        if (productId <= 0)
            return url ?? "";
        if (RequiresProduct(null, url))
        {
            if (ProductId(url) != productId)
                throw new MessageDeliveryException(true);
            return url!;
        }
        if (string.IsNullOrEmpty(url))
            return $"/crm/products/{productId}";
        if (!url.StartsWith('/') || url.StartsWith("//") || url.Contains('#'))
            throw new MessageDeliveryException(true);
        return url + (url.Contains('?') ? "&" : "?") + "productId=" + productId.ToString(CultureInfo.InvariantCulture);
    }

    public static Task<bool> AllowedAsync(DbConnection connection, DbTransaction tx, int productId, int userId,
        CancellationToken ct) => ProductMutationAccess.AuthorizeAsync(connection, tx, productId, userId, cancellationToken: ct);

    public static async Task<IReadOnlyList<int>> BroadcastRecipientsAsync(DbConnection connection, DbTransaction tx,
        int productId, CancellationToken ct) => (await connection.QueryAsync<int>(new CommandDefinition(
            "SELECT u.ID FROM dbo.Users u CROSS JOIN dbo.Products p WHERE p.ID=@ProductId " +
            "AND u.Is_Active=1 AND u.Is_Delete=0 AND " +
            ProductMembershipAccess.EligibleMemberPredicate.Replace("@UserId", "u.ID", StringComparison.Ordinal),
            new { ProductId = productId }, tx, cancellationToken: ct))).ToArray();

    // URLs written by BindProduct have a numeric productId or /crm/products/{id}.
    // Legacy rows with business icons but no trustworthy scope remain stored, but hidden.
    // Historical URLs are not rewritten. Ambiguous repeated keys fail closed; a
    // simultaneous numeric path must identify the same authorized product.
    /// <summary>Condition on dbo.Messages (named Messages): may @UserId still see this notification?</summary>
    public static string VisibleSql(SqlDialect dialect)
    {
        var url = dialect.Provider == DatabaseProvider.PostgreSql ? PostgreSqlUrlScope : SqlServerUrlScope;
        return "((ISNULL(Messages.Icon,'') NOT IN ('calendar-clock','task-assigned','task-unassigned','@','delivery-followup') " +
            $"AND NOT ({url.HasQuery}) AND NOT ({url.HasPath})) OR EXISTS (SELECT 1 FROM dbo.Products p " +
            $"WHERE p.ID=(CASE WHEN {url.HasQuery} THEN {url.QueryProduct} WHEN {url.HasPath} THEN {url.PathProduct} END) AND " +
            ProductMembershipAccess.EligibleMemberPredicate +
            $" AND (NOT ({url.HasPath}) OR p.ID=({url.PathProduct})) AND (NOT ({url.HasQuery}) OR {url.HasOneQuery})" +
            " AND EXISTS(SELECT 1 FROM dbo.Users nu WHERE nu.ID=@UserId AND nu.Is_Active=1 AND nu.Is_Delete=0)))";
    }

    /// <summary>SQL that finds the product in a notification's URL. Product keys are ASCII and ignore case.</summary>
    private sealed record UrlScopeSql(string HasQuery, string HasOneQuery, string QueryProduct, string HasPath, string PathProduct);

    private static readonly UrlScopeSql SqlServerUrlScope = CreateSqlServerUrlScope();
    private static readonly UrlScopeSql PostgreSqlUrlScope = CreatePostgreSqlUrlScope();

    private static UrlScopeSql CreateSqlServerUrlScope()
    {
        // Independent of the catalog's Turkish collation.
        const string url = "(ISNULL(Messages.Action_URL,'') COLLATE Latin1_General_100_CI_AS)";
        const string queryTail = $"SUBSTRING({url},CASE WHEN CHARINDEX('?productId=',{url})>0 THEN CHARINDEX('?productId=',{url})+11 ELSE CHARINDEX('&productId=',{url})+11 END,500)";
        const string pathTail = $"SUBSTRING({url},15,500)";
        return new(
            HasQuery: $"CHARINDEX('?productId=',{url})>0 OR CHARINDEX('&productId=',{url})>0",
            HasOneQuery: $"LEN({url})-LEN(REPLACE(REPLACE({url},'?productId=',''),'&productId=',''))=11",
            QueryProduct: Number($"LEFT({queryTail},PATINDEX('%[&#]%',({queryTail})+'&')-1)"),
            HasPath: $"{url} LIKE '/crm/products/%'",
            PathProduct: Number($"LEFT({pathTail},PATINDEX('%[/?#&]%',({pathTail})+'/')-1)"));

        static string Number(string value) =>
            $"CASE WHEN ({value})<>'' AND ({value}) COLLATE Latin1_General_100_BIN2 NOT LIKE '%[^0-9]%' THEN TRY_CONVERT(int,({value})) END";
    }

    private static UrlScopeSql CreatePostgreSqlUrlScope()
    {
        const string url = "(COALESCE(Messages.Action_URL,'') COLLATE \"C\")";
        return new(
            HasQuery: $"{url} ~* '[?&]productId='",
            HasOneQuery: $"regexp_count({url},'[?&]productId=',1,'i')=1",
            QueryProduct: $"dbo.try_int(substring({url} from '(?i)[?&]productId=([0-9]+)(?:[&#]|$)'))",
            HasPath: $"{url} ~* '^/crm/products/'",
            PathProduct: $"dbo.try_int(substring({url} from '(?i)^/crm/products/([0-9]+)(?:[/?#&]|$)'))");
    }
}
