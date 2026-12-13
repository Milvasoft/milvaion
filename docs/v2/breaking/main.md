# Breaking changes: main

- **License.** Milvaion is Apache-2.0 again, worker SDKs and the project templates package included. Releases 2.0.0 to 2.8.0 were published under FSL-1.1-ALv2 and are available under Apache-2.0 as well. Before 2.0 the repository was Apache-2.0 and the NuGet packages declared MIT. Code generated from the project templates stays yours.
- **Job search.** `searchTerm` of `PATCH /jobs` and of the MCP tool `list_jobs` is split into words and every word must match, in the name, description, tags, job type or external id. It was one phrase in the name, tags or job type. The limit is 200 characters.
