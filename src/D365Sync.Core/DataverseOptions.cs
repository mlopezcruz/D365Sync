namespace D365Sync.Core;

public sealed class DataverseOptions
{
    public string Url { get; set; } = "";
    public string TenantId { get; set; } = "";
    public string ClientId { get; set; } = "";
    public string ClientSecret { get; set; } = "";
}