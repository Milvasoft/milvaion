# Breaking changes: main

- **License.** 2.0 and later, including every worker SDK and the project templates package, is licensed under FSL-1.1-ALv2. Before 2.0 the repository was Apache-2.0 and the NuGet packages declared MIT; those versions keep the license they were published under. Code generated from the project templates stays yours; the READMEs inside the generated projects are unchanged.
- **Job search.** `searchTerm` of `PATCH /jobs` and of the MCP tool `list_jobs` is split into words and every word must match, in the name, description, tags, job type or external id. It was one phrase in the name, tags or job type. The limit is 200 characters.
