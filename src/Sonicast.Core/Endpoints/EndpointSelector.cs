namespace Sonicast.Core.Endpoints;

/// <summary>
/// Resolves a user token to an exact endpoint ID. Accepted tokens, in order: the exact endpoint ID;
/// a 1-based index into the active-endpoint list printed by <c>sonicast list</c>; a unique prefix
/// (≥ 4 hex characters) of the endpoint's short ID. Friendly names are never used, because they can be duplicated.
/// </summary>
public static class EndpointSelector
{
    /// <summary>Minimum short-ID prefix length accepted.</summary>
    public const int MinimumPrefixLength = 4;

    /// <summary>
    /// Short display ID: the first 8 hex characters of the last GUID in the endpoint ID
    /// (MMDevice IDs look like <c>{0.0.0.00000000}.{guid}</c>). Falls back to the whole ID.
    /// </summary>
    public static string ShortId(string endpointId)
    {
        ArgumentNullException.ThrowIfNull(endpointId);
        var open = endpointId.LastIndexOf('{');
        if (open >= 0 && endpointId.Length - open > 9)
        {
            return endpointId.Substring(open + 1, 8).ToLowerInvariant();
        }

        return endpointId;
    }

    /// <summary>
    /// Resolves <paramref name="token"/> against <paramref name="activeEndpoints"/> (the order printed by
    /// <c>list</c>) and <paramref name="allEndpoints"/> (for exact IDs of inactive endpoints).
    /// Returns false with a reason when the token is unknown or ambiguous.
    /// </summary>
    public static bool TryResolve(
        string token,
        IReadOnlyList<EndpointInfo> activeEndpoints,
        IReadOnlyList<EndpointInfo> allEndpoints,
        out string endpointId,
        out string error)
    {
        endpointId = string.Empty;
        error = string.Empty;
        token = token.Trim();
        if (token.Length == 0)
        {
            error = "Empty endpoint reference.";
            return false;
        }

        foreach (var e in allEndpoints)
        {
            if (string.Equals(e.Id, token, StringComparison.OrdinalIgnoreCase))
            {
                endpointId = e.Id;
                return true;
            }
        }

        var indexText = token.StartsWith('#') ? token[1..] : token;
        if (int.TryParse(indexText, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var index))
        {
            if (index >= 1 && index <= activeEndpoints.Count)
            {
                endpointId = activeEndpoints[index - 1].Id;
                return true;
            }

            if (token.StartsWith('#') || indexText.Length < MinimumPrefixLength)
            {
                error = $"Endpoint index {index} is out of range (1..{activeEndpoints.Count}). Run 'sonicast list'.";
                return false;
            }
        }

        if (token.Length < MinimumPrefixLength)
        {
            error = $"'{token}' is not an index, exact ID, or short-ID prefix of at least {MinimumPrefixLength} characters.";
            return false;
        }

        string? match = null;
        var matches = 0;
        foreach (var e in allEndpoints)
        {
            if (ShortId(e.Id).StartsWith(token, StringComparison.OrdinalIgnoreCase))
            {
                matches++;
                match = e.Id;
            }
        }

        if (matches == 1)
        {
            endpointId = match!;
            return true;
        }

        error = matches == 0
            ? $"No endpoint matches '{token}'. Run 'sonicast list'."
            : $"'{token}' is ambiguous ({matches} endpoints match). Use a longer prefix or the exact ID.";
        return false;
    }
}
