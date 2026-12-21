using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Netor.Saynextor.Tools.Mcp;

public static class McpConfigValidator
{
    private static readonly Regex IdPattern = new("\\A[a-z][a-z0-9-]*\\z", RegexOptions.CultureInvariant);

    public static IReadOnlyList<string> Validate(McpConfig? config)
    {
        var errors = new List<string>();
        if (config is null)
        {
            errors.Add("Configuration is required.");
            return errors;
        }

        if (config.Version != 1) errors.Add("Version must be 1.");
        if (string.IsNullOrWhiteSpace(config.Id) || !IdPattern.IsMatch(config.Id)) errors.Add("Id must start with a lowercase ASCII letter and contain only lowercase ASCII letters, digits, or hyphens.");
        if (string.IsNullOrWhiteSpace(config.DisplayName)) errors.Add("DisplayName is required.");
        if (!string.Equals(config.Transport, "stdio", StringComparison.Ordinal) &&
        !string.Equals(config.Transport, "http", StringComparison.Ordinal))
        errors.Add("Transport must be stdio or http.");
        if (string.Equals(config.Transport, "stdio", StringComparison.Ordinal) && string.IsNullOrWhiteSpace(config.Command))
        errors.Add("Command is required for the stdio transport.");
        if (string.Equals(config.Transport, "http", StringComparison.Ordinal))
        {
            if (string.IsNullOrWhiteSpace(config.Url) ||
                !Uri.TryCreate(config.Url, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            errors.Add("Url must be an absolute http or https endpoint for the http transport.");
        }
        if (config.Arguments is null || config.Arguments.Any(argument => argument is null)) errors.Add("Arguments must not contain null values.");
        if (config.Environment is null || config.Environment.Any(entry => string.IsNullOrWhiteSpace(entry.Key) || entry.Value is null)) errors.Add("Environment keys must be non-empty and values must not be null.");
        return errors;
    }

    public static IReadOnlyList<string> ValidateUniqueIds(IEnumerable<McpConfig> configs)
    {
        ArgumentNullException.ThrowIfNull(configs);
        var errors = new List<string>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var config in configs)
        {
            errors.AddRange(Validate(config));
            if (config is not null && !string.IsNullOrEmpty(config.Id) && !ids.Add(config.Id)) errors.Add("Duplicate Id.");
        }
        return errors;
    }
}
