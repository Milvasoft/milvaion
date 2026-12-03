using FluentValidation;
using Milvasoft.Components.CQRS.Command;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;
using Milvasoft.Interception.Interceptors.Logging;

namespace Milvaion.Application.Features.Projects;

/// <summary>
/// Creates a project. A caller who is not a super admin becomes its owner.
/// </summary>
public record CreateProjectCommand : ICommand<int>
{
    /// <summary>Display name, unique.</summary>
    public string Name { get; set; }

    /// <summary>Lowercase identifier, unique and never changed. Used in the <c>X-Milvaion-Project</c> header.</summary>
    public string Slug { get; set; }

    /// <summary>Description.</summary>
    public string Description { get; set; }

    /// <summary>Badge color as <c>#rrggbb</c>.</summary>
    public string Color { get; set; }
}

/// <summary>
/// Changes the name, description and color of a project. The slug never changes.
/// </summary>
public record UpdateProjectCommand : ICommand<int>
{
    /// <summary>Id.</summary>
    public int Id { get; set; }

    /// <summary>Display name, unique.</summary>
    public string Name { get; set; }

    /// <summary>Description.</summary>
    public string Description { get; set; }

    /// <summary>Badge color as <c>#rrggbb</c>.</summary>
    public string Color { get; set; }
}

/// <summary>
/// Archives a project: it becomes read-only and its schedules pause. The Default project cannot be archived.
/// </summary>
public record ArchiveProjectCommand : ICommand<int>
{
    /// <summary>Id.</summary>
    public int Id { get; set; }
}

/// <summary>
/// Restores an archived project.
/// </summary>
public record RestoreProjectCommand : ICommand<int>
{
    /// <summary>Id.</summary>
    public int Id { get; set; }
}

/// <summary>
/// Deletes a project. An empty project goes at once. One that holds data must be archived first, and the request must
/// repeat its slug in <see cref="ConfirmSlug"/>; everything it holds is deleted with it.
/// </summary>
public record DeleteProjectCommand : ICommand<int>
{
    /// <summary>Id.</summary>
    public int Id { get; set; }

    /// <summary>The project's slug, typed by the person deleting it. Required when it holds data.</summary>
    public string ConfirmSlug { get; set; }
}

/// <summary>
/// Turns projects on or off at runtime. Refused while <c>MilvaionConfig:Projects:Enabled</c> is set.
/// </summary>
public record SetProjectsEnabledCommand : ICommand<bool>
{
    /// <summary>On or off.</summary>
    public bool Enabled { get; set; }
}

/// <summary>
/// Project creation validations.
/// </summary>
public sealed class CreateProjectCommandValidator : AbstractValidator<CreateProjectCommand>
{
    ///<inheritdoc cref="CreateProjectCommandValidator"/>
    public CreateProjectCommandValidator()
    {
        RuleFor(c => c.Name).NotEmpty().WithMessage("Name is required.")
                            .MaximumLength(ProjectRules.MaxNameLength).WithMessage($"Name must be at most {ProjectRules.MaxNameLength} characters.");
        RuleFor(c => c.Slug).Custom((slug, context) =>
        {
            if (ProjectRules.CheckSlug(slug?.Trim()) is { } error)
                context.AddFailure(nameof(CreateProjectCommand.Slug), error);
        });
        RuleFor(c => c.Description).MaximumLength(ProjectRules.MaxDescriptionLength).WithMessage($"Description must be at most {ProjectRules.MaxDescriptionLength} characters.");
        RuleFor(c => c.Color).Must(c => string.IsNullOrWhiteSpace(c) || ProjectRules.ColorPattern().IsMatch(c.Trim())).WithMessage("Color must look like #3d45aa.");
    }
}

/// <summary>
/// Project update validations.
/// </summary>
public sealed class UpdateProjectCommandValidator : AbstractValidator<UpdateProjectCommand>
{
    ///<inheritdoc cref="UpdateProjectCommandValidator"/>
    public UpdateProjectCommandValidator()
    {
        RuleFor(c => c.Name).NotEmpty().WithMessage("Name is required.")
                            .MaximumLength(ProjectRules.MaxNameLength).WithMessage($"Name must be at most {ProjectRules.MaxNameLength} characters.");
        RuleFor(c => c.Description).MaximumLength(ProjectRules.MaxDescriptionLength).WithMessage($"Description must be at most {ProjectRules.MaxDescriptionLength} characters.");
        RuleFor(c => c.Color).Must(c => string.IsNullOrWhiteSpace(c) || ProjectRules.ColorPattern().IsMatch(c.Trim())).WithMessage("Color must look like #3d45aa.");
    }
}

/// <summary>
/// Handles project creation.
/// </summary>
[Log]
[UserActivityTrack(UserActivity.CreateProject)]
public record CreateProjectCommandHandler(IMilvaionRepositoryBase<Project> ProjectRepository,
                                          IMilvaionRepositoryBase<ProjectMembership> MembershipRepository,
                                          IMilvaionRepositoryBase<Role> RoleRepository,
                                          ProjectCaller Caller,
                                          IProjectDirectory Directory,
                                          IProjectsFeature Feature) : IInterceptable, ICommandHandler<CreateProjectCommand, int>
{
    /// <inheritdoc/>
    public async Task<Response<int>> Handle(CreateProjectCommand request, CancellationToken cancellationToken)
    {
        var name = request.Name.Trim();
        var slug = request.Slug.Trim().ToLowerInvariant();
        var normalizedName = name.ToLower();

        if (await ProjectRepository.AnyAsync(p => p.Slug == slug, cancellationToken: cancellationToken))
            return Response<int>.Error(default, $"A project with the slug '{slug}' already exists.");

        if (await ProjectRepository.AnyAsync(p => p.Name.ToLower() == normalizedName, cancellationToken: cancellationToken))
            return Response<int>.Error(default, $"A project named '{name}' already exists.");

        var project = new Project
        {
            Name = name,
            Slug = slug,
            Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim(),
            Color = ProjectRules.NormalizeColor(request.Color),
            Settings = new ProjectSettingsDocument()
        };

        await ProjectRepository.AddAsync(project, cancellationToken);

        // Someone who may create projects but is not a super admin would otherwise create a project nobody but a super admin can enter.
        if (!Caller.IsSuperAdmin && await Caller.GetUserIdAsync(cancellationToken) is { } userId)
        {
            var owner = await RoleRepository.GetFirstOrDefaultAsync(r => r.Name == ProjectRoleSeeds.OwnerRoleName && r.Scope == RoleScope.Project,
                                                                    projection: r => new Role { Id = r.Id },
                                                                    cancellationToken: cancellationToken);

            if (owner is not null)
            {
                await MembershipRepository.AddAsync(new ProjectMembership { ProjectId = project.Id, UserId = userId, RoleId = owner.Id, Source = ExternalProvider.Local }, cancellationToken);
                Directory.InvalidateUser(userId);
            }
        }

        Directory.InvalidateProject(project.Id, project.Slug);
        Feature.InvalidateProjectCount();

        return Response<int>.Success(project.Id);
    }
}

/// <summary>
/// Handles project updates.
/// </summary>
[Log]
[UserActivityTrack(UserActivity.UpdateProject)]
public record UpdateProjectCommandHandler(IMilvaionRepositoryBase<Project> ProjectRepository, IProjectDirectory Directory) : IInterceptable, ICommandHandler<UpdateProjectCommand, int>
{
    /// <inheritdoc/>
    public async Task<Response<int>> Handle(UpdateProjectCommand request, CancellationToken cancellationToken)
    {
        var project = await ProjectRepository.GetByIdAsync(request.Id, cancellationToken: cancellationToken);

        if (project is null)
            return Response<int>.Error(request.Id, "The project does not exist.");

        var name = request.Name.Trim();
        var normalizedName = name.ToLower();

        if (await ProjectRepository.AnyAsync(p => p.Id != request.Id && p.Name.ToLower() == normalizedName, cancellationToken: cancellationToken))
            return Response<int>.Error(request.Id, $"A project named '{name}' already exists.");

        project.Name = name;
        project.Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim();
        project.Color = ProjectRules.NormalizeColor(request.Color);

        await ProjectRepository.UpdateAsync(project, cancellationToken, p => p.Name, p => p.Description, p => p.Color);

        Directory.InvalidateProject(project.Id, project.Slug);

        return Response<int>.Success(project.Id);
    }
}

/// <summary>
/// Handles archiving.
/// </summary>
[Log]
[UserActivityTrack(UserActivity.ArchiveProject)]
public record ArchiveProjectCommandHandler(IMilvaionRepositoryBase<Project> ProjectRepository, IProjectDirectory Directory) : IInterceptable, ICommandHandler<ArchiveProjectCommand, int>
{
    /// <inheritdoc/>
    public async Task<Response<int>> Handle(ArchiveProjectCommand request, CancellationToken cancellationToken)
    {
        var project = await ProjectRepository.GetByIdAsync(request.Id, cancellationToken: cancellationToken);

        if (project is null)
            return Response<int>.Error(request.Id, "The project does not exist.");

        if (project.IsDefault || project.Id == ProjectDefaults.DefaultProjectId)
            return Response<int>.Error(request.Id, "The Default project cannot be archived.");

        if (project.ArchivedAt is not null)
            return Response<int>.Success(project.Id);

        project.ArchivedAt = DateTime.UtcNow;

        await ProjectRepository.UpdateAsync(project, cancellationToken, p => p.ArchivedAt);

        Directory.InvalidateProject(project.Id, project.Slug);

        return Response<int>.Success(project.Id);
    }
}

/// <summary>
/// Handles restoring.
/// </summary>
[Log]
[UserActivityTrack(UserActivity.RestoreProject)]
public record RestoreProjectCommandHandler(IMilvaionRepositoryBase<Project> ProjectRepository, IProjectDirectory Directory) : IInterceptable, ICommandHandler<RestoreProjectCommand, int>
{
    /// <inheritdoc/>
    public async Task<Response<int>> Handle(RestoreProjectCommand request, CancellationToken cancellationToken)
    {
        var project = await ProjectRepository.GetByIdAsync(request.Id, cancellationToken: cancellationToken);

        if (project is null)
            return Response<int>.Error(request.Id, "The project does not exist.");

        if (project.ArchivedAt is null)
            return Response<int>.Success(project.Id);

        project.ArchivedAt = null;

        await ProjectRepository.UpdateAsync(project, cancellationToken, p => p.ArchivedAt);

        Directory.InvalidateProject(project.Id, project.Slug);

        return Response<int>.Success(project.Id);
    }
}

/// <summary>
/// Handles deletion. Nothing is lost by accident: a project that holds data must be archived first and its slug typed.
/// </summary>
[Log]
[UserActivityTrack(UserActivity.DeleteProject)]
public record DeleteProjectCommandHandler(IMilvaionRepositoryBase<Project> ProjectRepository,
                                          IProjectAdministration Administration,
                                          IProjectDirectory Directory,
                                          IProjectsFeature Feature) : IInterceptable, ICommandHandler<DeleteProjectCommand, int>
{
    /// <inheritdoc/>
    public async Task<Response<int>> Handle(DeleteProjectCommand request, CancellationToken cancellationToken)
    {
        var project = await ProjectRepository.GetByIdAsync(request.Id, cancellationToken: cancellationToken);

        if (project is null)
            return Response<int>.Error(request.Id, "The project does not exist.");

        if (project.IsDefault || project.Id == ProjectDefaults.DefaultProjectId)
            return Response<int>.Error(request.Id, "The Default project cannot be deleted.");

        var usage = (await Administration.GetUsageAsync([project.Id], countHistory: false, cancellationToken))[project.Id];

        if (!usage.IsEmpty)
        {
            if (project.ArchivedAt is null)
                return Response<int>.Error(request.Id, "This project holds data. Archive it first; then it can be deleted with everything in it.");

            if (!string.Equals(request.ConfirmSlug?.Trim(), project.Slug, StringComparison.Ordinal))
                return Response<int>.Error(request.Id, $"This project holds data, which is deleted with it. Type its slug, '{project.Slug}', to confirm.");
        }

        await Administration.DeleteProjectAsync(project.Id, cancellationToken);

        Directory.InvalidateProject(project.Id, project.Slug);
        Feature.InvalidateProjectCount();

        return Response<int>.Success(project.Id);
    }
}

/// <summary>
/// Handles the runtime switch.
/// </summary>
[Log]
[UserActivityTrack(UserActivity.SwitchProjects)]
public record SetProjectsEnabledCommandHandler(IProjectsFeature Feature) : IInterceptable, ICommandHandler<SetProjectsEnabledCommand, bool>
{
    /// <inheritdoc/>
    public async Task<Response<bool>> Handle(SetProjectsEnabledCommand request, CancellationToken cancellationToken)
    {
        if (Feature.Source == ProjectsSwitchSource.Configuration)
            return Response<bool>.Error(Feature.Enabled, "MilvaionConfig:Projects:Enabled is set in the configuration, which wins over this switch. Remove it from the configuration to switch projects here.");

        await Feature.SetEnabledAsync(request.Enabled, cancellationToken);

        return Response<bool>.Success(request.Enabled);
    }
}
