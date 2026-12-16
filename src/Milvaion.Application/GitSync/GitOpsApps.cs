using Milvaion.Application.Features.Apps;
using Milvaion.Domain;
using System.Text.Json;

namespace Milvaion.Application.GitSync;

/// <summary>
/// An app as kept in the repository (<c>apps/&lt;name&gt;.json</c>): its page, who may open it and whether it is published.
/// </summary>
/// <remarks>
/// The address token is never in the file. An app a pull creates gets an address nobody has seen; make a new one in the
/// app's settings to share it.
/// </remarks>
public sealed class GitAppSpec
{
    /// <summary>Always <c>app</c>.</summary>
    public string Kind { get; set; } = "app";

    /// <summary>Id of the app.</summary>
    public Guid Id { get; set; }

    /// <summary>Name.</summary>
    public string Name { get; set; }

    /// <summary>Description.</summary>
    public string Description { get; set; }

    /// <summary>Who may open it.</summary>
    public AppAccess Access { get; set; }

    /// <summary>Roles that may open it when <see cref="Access"/> is Roles.</summary>
    public List<string> Roles { get; set; } = [];

    /// <summary>Sites that may embed it in a frame.</summary>
    public List<string> AllowedOrigins { get; set; } = [];

    /// <summary>Whether its address answers.</summary>
    public bool IsPublished { get; set; }

    /// <summary>The page: its components.</summary>
    public AppDefinition Definition { get; set; }
}

public static partial class GitOpsFormat
{
    /// <summary>Folder of apps.</summary>
    public const string AppsFolder = "apps";

    /// <summary>The spec of an app.</summary>
    public static GitAppSpec ToSpec(MilvaionApp app)
    {
        var settings = AppSettings.Read(app.Settings);

        return new()
        {
            Id = app.Id,
            Name = app.Name,
            Description = NullIfEmpty(app.Description),
            Access = app.Access,
            Roles = [.. settings.Roles ?? []],
            AllowedOrigins = [.. settings.AllowedOrigins ?? []],
            IsPublished = app.IsPublished,
            Definition = AppDefinition.Read(app.Definition),
        };
    }

    /// <summary>
    /// Reads and checks the file of an app, cleaned as the API cleans it, so an app that did not change has the same hash
    /// in the file and in the project.
    /// </summary>
    private static GitAppSpec ReadApp(string path, string content)
    {
        var app = JsonSerializer.Deserialize<GitAppSpec>(content, Json) ?? throw new FormatException("The file is empty.");

        if (string.IsNullOrWhiteSpace(app.Name))
            throw new FormatException("An app needs a name.");

        if (!Enum.IsDefined(app.Access))
            throw new FormatException("access is Public, SignedIn or Roles.");

        var definition = AppDefinition.Parse(JsonSerializer.SerializeToNode(app.Definition ?? new AppDefinition(), Json), out var errors);
        var settings = new AppSettings { Roles = app.Roles, AllowedOrigins = app.AllowedOrigins }.Check(errors);

        if (app.Access == AppAccess.Roles && settings.Roles.Count == 0)
            errors.Add("roles: Name at least one role that may open the app.");

        if (errors.Count > 0)
            throw new FormatException(string.Join(' ', errors.Take(3)));

        app.Kind = "app";
        app.Id = app.Id == Guid.Empty ? IdFromPath(path) : app.Id;
        app.Name = app.Name.Trim();
        app.Description = NullIfEmpty(app.Description?.Trim());
        app.Roles = app.Access == AppAccess.Roles ? settings.Roles : [];
        app.AllowedOrigins = settings.AllowedOrigins;
        app.Definition = definition;

        return app;
    }
}
