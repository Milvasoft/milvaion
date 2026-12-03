using Milvaion.Application.Interfaces.Secrets;
using System.Text.Json;

namespace Milvaion.Application.Connectors;

/// <summary>
/// Checks what a connection sets against its connector.
/// </summary>
public static class ConnectorConnectionRules
{
    /// <summary>
    /// The stored definition of an imported connector.
    /// </summary>
    public static ConnectorDefinition Read(Connector row)
    {
        var definition = JsonSerializer.Deserialize<ConnectorDefinition>(row.Definition, ConnectorDefinition.JsonOptions);

        definition.Key = row.Key;
        definition.Name = row.Name;
        definition.Version = row.Version;

        return definition;
    }

    /// <summary>
    /// What <see cref="ConnectorRequestBuilder"/> takes.
    /// </summary>
    public static ConnectorConnectionSettings ToSettings(this ConnectorConnection connection) => new()
    {
        BaseUrl = connection.BaseUrl,
        Auth = connection.Auth,
        Settings = connection.Settings ?? [],
        Secrets = connection.Secrets ?? []
    };

    /// <summary>
    /// The problem of the connection, or null.
    /// </summary>
    public static string Check(ConnectorDefinition connector, ConnectorConnection connection)
    {
        if (connector.HasSecretUrl)
        {
            if (connection.BaseUrl is not null)
                return "The address of this connector is a secret, so it has no base URL.";
        }
        else if ((connection.BaseUrl is not null || string.IsNullOrEmpty(connector.BaseUrl)) && ConnectorRequestBuilder.CheckBaseUrl(connection.BaseUrl) is { } problem)
            return problem;

        var auth = connector.Auth.Find(a => a.Key == connection.Auth);

        if (auth is null && (connector.Auth.Count > 0 || connection.Auth is not null))
            return "The connector has no such authentication.";

        foreach (var name in connection.Settings.Keys.Where(name => !connector.Settings.Exists(s => s.Name == name)))
            return $"The connector has no setting '{name}'.";

        foreach (var field in connector.Settings)
        {
            var value = connection.Settings.GetValueOrDefault(field.Name);

            if (field.Required && string.IsNullOrWhiteSpace(value))
                return $"'{field.Label ?? field.Name}' is required.";

            if (value is { Length: > 500 } || value?.Any(char.IsControl) == true || SecretReferences.ContainsReference(value))
                return $"'{field.Label ?? field.Name}' is not valid.";
        }

        var slots = auth?.Secrets ?? [];

        foreach (var slot in connection.Secrets.Keys.Where(slot => !slots.Exists(s => s.Name == slot)))
            return $"The authentication has no secret '{slot}'.";

        return slots.Find(s => s.Required && string.IsNullOrWhiteSpace(connection.Secrets.GetValueOrDefault(s.Name))) is { } missing
            ? $"Choose the secret that holds '{missing.Label ?? missing.Name}'."
            : null;
    }
}
