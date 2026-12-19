namespace SimSwapApi.Security;

/// <summary>OAuth scopes from the spec's security requirements, one policy per operation.</summary>
public static class Scopes
{
    public const string All = "sim-swap";
    public const string Check = "sim-swap:check";
    public const string RetrieveDate = "sim-swap:retrieve-date";
}
