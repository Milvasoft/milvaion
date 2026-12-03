using CommandWorker.Jobs;
using CommandWorker.Options;
using CommandWorker.Services;
using FluentAssertions;
using Milvaion.Application.Importing;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Milvaion.UnitTests.ImportTests;

/// <summary>
/// Credentials become secret references, imported content is never trusted, and what the import generates is accepted
/// by the workers that read it.
/// </summary>
[Trait("Application Unit Tests", "Import safety and generated configuration.")]
public class ImportSafetyTests
{
    #region Secrets

    [Theory]
    [InlineData("password")]
    [InlineData("smtpPassword")]
    [InlineData("DB_PASSWORD")]
    [InlineData("apiKey")]
    [InlineData("x-api-key")]
    [InlineData("Authorization")]
    [InlineData("client_secret")]
    [InlineData("access-token")]
    [InlineData("connectionString")]
    public void SensitiveKeys_AreRecognised(string key) => ImportSecrets.IsSensitiveKey(key).Should().BeTrue();

    [Theory]
    [InlineData("passenger")]
    [InlineData("tokenizer_mode")]
    [InlineData("region")]
    [InlineData("Accept")]
    [InlineData("keyboard")]
    public void OrdinaryKeys_AreNotSecrets(string key) => ImportSecrets.IsSensitiveKey(key).Should().BeFalse();

    [Theory]
    [InlineData("Bearer abcdefghijklmnop")]
    [InlineData("eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxMjM0NTY3ODkwIn0.c2lnbmF0dXJl")]
    [InlineData("ghp_0123456789abcdefghijklmnopqrst")]
    [InlineData("xoxb-1234567890-abcdefghij")]
    [InlineData("AKIAABCDEFGHIJKLMNOP")]
    [InlineData("sk-ant-0123456789abcdefghij")]
    [InlineData("https://hooks.slack.com/services/T0/B0/XYZ")]
    public void TokenFormats_LookLikeCredentials(string value) => ImportSecrets.LooksLikeCredential(value).Should().BeTrue();

    [Fact]
    public void Url_PasswordAndSensitiveQueryParameters_BecomeReferences()
    {
        var secrets = new ImportSecrets("test");

        var url = secrets.ScrubUrl("https://user:hunter2@api.example.com/x?page=2&api_key=abc123&sig=zzz", "the address", "job:a", "a");

        url.Should().NotContain("hunter2").And.NotContain("abc123").And.NotContain("zzz");
        url.Should().Contain("page=2").And.Contain("user:{{secret:test-a-password}}@");
        secrets.Required.Select(s => s.Name).Should().BeEquivalentTo(["test-a-password", "test-a-api_key", "test-a-sig"]);
        secrets.Required.Should().OnlyContain(s => s.Items.SequenceEqual(new[] { "job:a" }));
    }

    [Fact]
    public void ConnectionString_PasswordBecomesAReference()
    {
        var secrets = new ImportSecrets("test");

        var result = secrets.ScrubConnectionString("Server=db;Database=x;User Id=sa;Password=Pa55word!;Encrypt=true", "the connection", "job:a", "a");

        result.Should().Be("Server=db;Database=x;User Id=sa;Password={{secret:test-a-password}};Encrypt=true");
    }

    [Theory]
    [InlineData("curl -u admin:s3cret https://x.example.com", "s3cret")]
    [InlineData("pg_dump --password=s3cret db", "s3cret")]
    [InlineData("API_TOKEN=s3cret ./run.sh", "s3cret")]
    [InlineData("curl -H 'Authorization: Bearer s3cretvalue' https://x.example.com", "s3cretvalue")]
    [InlineData("mysql -h db --password s3cret", "s3cret")]
    public void CommandLines_LoseTheirCredentials(string line, string credential)
    {
        var secrets = new ImportSecrets("test");

        var result = secrets.ScrubCommandLine(line, "the command", "job:a", "a");

        result.Should().NotContain(credential).And.Contain("{{secret:");
        ImportSecrets.Mask(line).Should().NotContain(credential).And.Contain("***");
    }

    [Fact]
    public void CommandLines_ThatReadVariables_AreLeftAlone()
    {
        var secrets = new ImportSecrets("test");

        secrets.ScrubCommandLine("pg_dump --password=$PGPASS db", "the command", "job:a", "a").Should().Be("pg_dump --password=$PGPASS db");
        secrets.Required.Should().BeEmpty();
    }

    [Fact]
    public void TheSameValue_GetsOneSecret_AndDifferentValuesWithOneNameGetTwo()
    {
        var secrets = new ImportSecrets("test");

        var first = secrets.Replace("one", "a", "job:a", "x");
        var again = secrets.Replace("one", "b", "job:b", "y");
        var other = secrets.Replace("two", "c", "job:c", "x");

        again.Should().Be(first);
        other.Should().NotBe(first);
        secrets.Required.Single(s => s.Name == "test-x").Items.Should().BeEquivalentTo(["job:a", "job:b"]);
    }

    [Fact]
    public void Plan_MarksSecretsTheProjectHas_AndFlagsTheOthers()
    {
        var environment = ImportFixtures.Environment();
        environment.SecretNames.Add("crontab-input-1-password");

        var plan = ImportPlanner.Plan(ImportSource.Crontab, [new ImportFile { Name = "input", Content = "0 1 * * * curl -u u:p1 https://a.example.com\n0 2 * * * curl -u u:p2 https://b.example.com\n" }], new ImportOptions(), environment);

        plan.Secrets.Single(s => s.Name == "crontab-input-1-password").Exists.Should().BeTrue();
        plan.Secrets.Single(s => s.Name == "crontab-input-2-password").Exists.Should().BeFalse();
        plan.Items[0].Status.Should().Be(ImportItemStatus.Converted);
        plan.Items[1].Status.Should().Be(ImportItemStatus.NeedsAttention);
        plan.Items[1].Job.IsActive.Should().BeFalse();
    }

    #endregion

    #region Untrusted content

    [Fact]
    public void Yaml_Anchors_AreRefused()
    {
        var act = () => ImportPlanner.Plan(ImportSource.Kestra, [new ImportFile { Name = "bomb.yml", Content = "a: &a [x, x]\nb: [*a, *a]\n" }], null, new ImportEnvironment());

        act.Should().Throw<ImportException>().WithMessage("*anchors*");
    }

    [Fact]
    public void Yaml_Tags_AreRefused()
    {
        var act = () => ImportParsing.YamlDocuments("id: !!python/object:os.system x\n", "evil.yml");

        act.Should().Throw<ImportException>().WithMessage("*tags*");
    }

    [Fact]
    public void Xml_WithADtd_IsRefused()
    {
        const string xml = """<?xml version="1.0"?><!DOCTYPE lolz [<!ENTITY lol "lol"><!ENTITY lol2 "&lol;&lol;">]><job-scheduling-data>&lol2;</job-scheduling-data>""";

        var act = () => ImportPlanner.Plan(ImportSource.Quartz, [new ImportFile { Name = "quartz_jobs.xml", Content = xml }], null, new ImportEnvironment());

        act.Should().Throw<ImportException>();
    }

    [Fact]
    public void Json_NestedTooDeep_IsRefused()
    {
        var deep = new string('[', 200) + new string(']', 200);

        var act = () => ImportPlanner.Plan(ImportSource.N8n, [new ImportFile { Name = "deep.json", Content = deep }], null, new ImportEnvironment());

        act.Should().Throw<ImportException>().WithMessage("*not valid JSON*");
    }

    [Fact]
    public void Files_LargerThanTheLimit_AreRefused()
    {
        var big = new string('#', ImportLimits.MaxTotalBytes + 1);

        var act = () => ImportPlanner.Plan(ImportSource.Crontab, [new ImportFile { Name = "big", Content = big }], null, new ImportEnvironment());

        act.Should().Throw<ImportException>().WithMessage("*MB*");
    }

    [Fact]
    public void Files_TooMany_AreRefused()
    {
        var files = Enumerable.Range(0, ImportLimits.MaxFiles + 1).Select(i => new ImportFile { Name = $"f{i}", Content = "0 1 * * * true" }).ToList();

        var act = () => ImportPlanner.Plan(ImportSource.Crontab, files, null, new ImportEnvironment());

        act.Should().Throw<ImportException>().WithMessage("*files*");
    }

    [Fact]
    public void Errors_NameTheFile_NeverItsContent()
    {
        var act = () => ImportPlanner.Plan(ImportSource.N8n, [new ImportFile { Name = "export.json", Content = "{ \"password\": \"hunter2\", " }], null, new ImportEnvironment());

        act.Should().Throw<ImportException>().Which.Message.Should().Contain("export.json").And.NotContain("hunter2");
    }

    [Fact]
    public void Stubs_DoNotTurnSourceNamesIntoCode()
    {
        var stub = StubGenerator.Generate([new StubJob(ImportNames.Identifier("Evil\"); System.Diagnostics.Process.Start(\"x"), "Evil */ class X {} /*\nType", "Run", [("a\"; b", "string")], "line one\nline two */")], "w", "Hangfire");
        var code = stub.First().Content;

        code.Should().NotContain("Process.Start(\"x\")");
        code.Should().NotContain("*/ class X");
        code.Split('\n').Where(l => l.TrimStart().StartsWith("///", StringComparison.Ordinal)).Should().NotContain(l => l.Contains("line two") && !l.Contains("line one"));
    }

    #endregion

    #region Commands

    [Theory]
    [InlineData("curl -fsS https://status.example.com/ping", "GET", "https://status.example.com/ping")]
    [InlineData("curl -s -X POST https://api.example.com/run > /dev/null 2>&1", "POST", "https://api.example.com/run")]
    [InlineData("/usr/bin/curl --request PUT --header 'Content-Type: application/json' --data '{\"a\":1}' https://api.example.com/x", "PUT", "https://api.example.com/x")]
    [InlineData("wget -q -O - https://www.example.com/warm", "GET", "https://www.example.com/warm")]
    [InlineData("wget --spider https://www.example.com/", "HEAD", "https://www.example.com/")]
    [InlineData("curl 'https://api.example.com/x?a=1&b=2'", "GET", "https://api.example.com/x?a=1&b=2")]
    public void PlainCurlAndWget_BecomeHttpJobs(string line, string method, string url)
    {
        var data = CommandMapping.TryHttp(line, new ImportSecrets("t"), "job:a", ["a"], []);

        data.Should().NotBeNull();
        data["method"].Text().Should().Be(method);
        data["url"].Text().Should().Be(url);
    }

    [Theory]
    [InlineData("curl https://a.example.com | sh")]
    [InlineData("curl https://a.example.com && echo ok")]
    [InlineData("curl -o /tmp/file https://a.example.com")]
    [InlineData("curl $URL")]
    [InlineData("curl https://a.example.com https://b.example.com")]
    [InlineData("rsync -a /src /dst")]
    [InlineData("curl ftp://files.example.com/x")]
    public void AnythingElse_StaysACommand(string line) => CommandMapping.TryHttp(line, new ImportSecrets("t"), "job:a", ["a"], []).Should().BeNull();

    [Fact]
    public void GeneratedCommands_AreAcceptedByTheCommandWorker()
    {
        foreach (var (source, folder) in new[] { (ImportSource.Crontab, "crontab"), (ImportSource.Kubernetes, "kubernetes"), (ImportSource.Kestra, "kestra") })
        {
            var plan = ImportFixtures.Plan(source, folder);
            var file = plan.Files.Single(f => f.Path == "commands.json");
            var options = JsonSerializer.Deserialize<CommandWorkerOptions>(JsonNode.Parse(file.Content)!["CommandWorker"]!.ToJsonString());

            options.Commands.Should().NotBeEmpty();

            var validate = () => CommandLineBuilder.ValidateConfiguration(options);
            validate.Should().NotThrow($"the commands of {folder} must be a valid Command worker configuration");

            foreach (var job in plan.Items.Select(i => i.Job).Concat(plan.Items.Where(i => i.Workflow != null).SelectMany(i => ImportWorkflows.ChildrenFirst(i.Workflow)).SelectMany(w => w.Jobs)).Where(j => j?.JobName == CommandMapping.CommandJobName))
            {
                // The job data with secrets resolved to placeholders, as the worker receives it.
                var resolved = System.Text.RegularExpressions.Regex.Replace(job.JobData.ToJsonString(), @"{{secret:([^}]*)}}", "resolved-$1");
                var data = JsonSerializer.Deserialize<CommandJobData>(resolved, new JsonSerializerOptions(JsonSerializerDefaults.Web));
                var build = () => CommandLineBuilder.Build(data, options);

                build.Should().NotThrow($"{job.DisplayName} must run its command");
            }
        }
    }

    [Fact]
    public void ShellCommands_PassCredentialsAsParameters_NotInTheLine()
    {
        var secrets = new ImportSecrets("t");
        var command = CommandMapping.Shell("c", "backup --password=hunter2 --to {bucket}", new Dictionary<string, string> { ["MODE"] = "full", ["DB_PASSWORD"] = "pw" }, "d", secrets, "job:a", ["a"]);
        var definition = command.Definition.ToJsonString();

        definition.Should().NotContain("hunter2").And.NotContain("\"pw\"");
        definition.Should().Contain("$MILVAION_PARAM_PASSWORD").And.Contain("{{bucket}}");
        command.JobData["parameters"]!["password"].Text().Should().StartWith("{{secret:");
        command.JobData["parameters"]!["db_password"].Text().Should().StartWith("{{secret:");
    }

    #endregion

    [Fact]
    public void Zip_HoldsEveryGeneratedFile()
    {
        var plan = ImportFixtures.Plan(ImportSource.Hangfire, "hangfire");
        var zip = StubGenerator.Zip(plan.Files);

        using var archive = new System.IO.Compression.ZipArchive(new MemoryStream(zip));

        archive.Entries.Select(e => e.FullName).Should().BeEquivalentTo(plan.Files.Select(f => f.Path));

        using var reader = new StreamReader(archive.GetEntry("stubs/CleanupJob.cs")!.Open(), Encoding.UTF8);
        reader.ReadToEnd().Should().Contain("public class CleanupJob : IAsyncJob");
    }
}
