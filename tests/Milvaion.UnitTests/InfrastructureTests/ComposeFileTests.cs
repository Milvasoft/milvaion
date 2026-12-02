using FluentAssertions;
using System.Text.RegularExpressions;

namespace Milvaion.UnitTests.InfrastructureTests;

[Trait("Infrastructure Unit Tests", "Compose file unit tests.")]
public class ComposeFileTests
{
    private static string Read(string name)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "Milvaion.slnx")))
            directory = directory.Parent;

        directory.Should().NotBeNull("the tests run inside the repository");

        return File.ReadAllText(Path.Combine(directory.FullName, "deploy", "compose", name)).ReplaceLineEndings("\n");
    }

    [Theory]
    [InlineData("standalone.yml")]
    [InlineData("all-in-one.yml")]
    public void ComposeFile_ShouldCarryNoSecretValues(string name)
    {
        // A password, secret or key may only come from the generator ("$$(...)") or from a generated file.
        var assignments = Regex.Matches(Read(name), """(?:PASS|Password|PASSWORD|Secret|SymmetricPublicKey|EncryptionKey)(?:_FILE)?['"]?\s*[:=]\s*(.+)""");

        assignments.Should().NotBeEmpty();

        foreach (Match assignment in assignments)
            Regex.IsMatch(assignment.Groups[1].Value, """\$\$\(|^/run/milvaion/""").Should().BeTrue($"'{assignment.Value}' must not be a literal");
    }

    [Theory]
    [InlineData("standalone.yml")]
    [InlineData("all-in-one.yml")]
    public void ComposeFile_ShouldPublishTheApiOnly_OnLoopback(string name)
    {
        var text = Read(name);

        Regex.Matches(text, @"^\s+ports:", RegexOptions.Multiline).Should().ContainSingle();
        text.Should().Contain("\"${MILVAION_BIND:-127.0.0.1}:${MILVAION_PORT:-5000}:5000\"");
    }

    [Fact]
    public void Standalone_ShouldNeedPostgresOnly()
    {
        var text = Read("standalone.yml");

        text.Should().Contain("MilvaionConfig__Coordination__Type: Postgres").And.Contain("MilvaionConfig__Transport__Type: Postgres");
        text.Should().NotContainAny("image: redis", "image: rabbitmq");
    }
}
