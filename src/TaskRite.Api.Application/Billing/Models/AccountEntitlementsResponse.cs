namespace TaskRite.Api.Application.Billing.Models;

/// <summary>What an account may use. Visible to every member, so it carries no financial data.</summary>
public sealed record AccountEntitlementsResponse(
    int? AccountId,
    string DeploymentType,
    IReadOnlyCollection<BillingFeatureDto> Features,
    IReadOnlyCollection<BillingUsageDto> Usage);
