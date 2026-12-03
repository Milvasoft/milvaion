# Breaking changes: projects

- **The projects switch moved to Settings.** `MilvaionConfig:Projects:Enabled` is now optional. When it is set it wins, as before; when it is not set, a super admin turns projects on in **Settings → Projects** (off by default). An installation that set it to `true` on 1.6 keeps projects on.
- **Rows of other projects stay hidden while projects are off.** In 1.6 a request with projects off saw every row, because only the Default project existed. When other projects exist and projects are turned off, requests still run in the Default project and see its rows only.
- **Archived projects pause their schedules.** Due jobs of an archived project are looked at again a minute later instead of running, and cron workflows do not start. On restore, each job's missed run policy decides about the runs it missed.
- **Three project roles are created at startup**: Project Owner, Project Editor and Project Viewer, with the `Project` scope, unless a role of that name exists (deleted ones count).
- **New permissions**: `ProjectManagement.List`, `.Create`, `.Update`, `.Archive`, `.Delete`, `.Move` (instance) and `ProjectMemberManagement.List`, `.Update` (project). Existing roles do not get them.
- **Role scope in the API.** `POST /roles/role` takes `scope` (`0` instance, the default, or `1` project). A project role may hold project permissions only. `GET /roles` and `GET /roles/role` return `scope`. `POST` and `PUT /users/user` refuse project roles: they are given through project memberships.
- **Identity provider mappings.** A role mapping may grant project memberships (`projects: [{ project, role }]`) instead of, or besides, local roles; configuration providers use `ProjectMappings`. A group that is mapped only to projects is not mirrored as a role. A mapping to local roles grants instance roles only; a project role named there grants nothing.
- The migration adds `Projects.Color`.
- `UserActivity` gains `CreateProject`, `UpdateProject`, `ArchiveProject`, `RestoreProject`, `DeleteProject`, `SaveProjectMember`, `RemoveProjectMember`, `MoveProjectResources` and `SwitchProjects`, appended after the connector activities.
- MCP gains two read-only tools, `list_projects` and `get_current_project`.
