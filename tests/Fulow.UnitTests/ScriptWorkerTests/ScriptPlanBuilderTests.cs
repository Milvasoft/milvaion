using FluentAssertions;
using Milvasoft.Fulow.Sdk.Worker.Exceptions;
using ScriptWorker.Jobs;
using ScriptWorker.Options;
using ScriptWorker.Services;
using System.Formats.Tar;

namespace Fulow.UnitTests.ScriptWorkerTests;

[Trait("Worker Unit Tests", "ScriptWorker plans: files, steps, environment and run script.")]
public class ScriptPlanBuilderTests
{
    private static ScriptPlan Build(ScriptJobData data, ScriptWorkerOptions options = null)
        => ScriptPlanBuilder.Build(data, options ?? new ScriptWorkerOptions(), "/work", posix: true, isContainer: true);

    [Fact]
    public void Build_Python_ShouldInstallDependenciesThenRunMainWithArguments()
    {
        var plan = Build(new ScriptJobData
        {
            Language = ScriptLanguage.Python,
            Code = "print('hi')",
            Dependencies = ["requests==2.32.3", "pandas"],
            Arguments = ["--date", "2026-12-10"],
        });

        plan.MainFile.Should().Be("main.py");
        plan.Files["main.py"].Should().Be("print('hi')");
        plan.HasDependencies.Should().BeTrue();
        plan.Steps.Should().HaveCount(2);
        plan.Steps[0].Tool.Should().Be("python");
        plan.Steps[0].Arguments.Should().Equal("-m", "pip", "install", "--quiet", "--disable-pip-version-check", "--no-input", "--target", "/work/.fulow/deps", "--", "requests==2.32.3", "pandas");
        plan.Steps[1].Arguments.Should().Equal("main.py", "--date", "2026-12-10");
        plan.Environment["PYTHONPATH"].Should().Be("/work/.fulow/deps");
        plan.Environment["FULOW_OUTPUTS_FILE"].Should().Be("/work/outputs.json");
        plan.Environment["HOME"].Should().Be("/work/.fulow/home");
        plan.OutputsFile.Should().Be("/work/outputs.json");
    }

    [Theory]
    [InlineData(ScriptLanguage.Node, "main.js", "node")]
    [InlineData(ScriptLanguage.PowerShell, "main.ps1", "pwsh")]
    [InlineData(ScriptLanguage.Bash, "main.sh", "bash")]
    [InlineData(ScriptLanguage.Sh, "main.sh", "sh")]
    [InlineData(ScriptLanguage.CSharp, "main.cs", "dotnet")]
    [InlineData(ScriptLanguage.TypeScript, "main.ts", "bun")]
    [InlineData(ScriptLanguage.Deno, "main.ts", "deno")]
    [InlineData(ScriptLanguage.Java, "main.java", "java")]
    [InlineData(ScriptLanguage.Groovy, "main.groovy", "groovy")]
    [InlineData(ScriptLanguage.Ruby, "main.rb", "ruby")]
    [InlineData(ScriptLanguage.Php, "main.php", "php")]
    [InlineData(ScriptLanguage.Perl, "main.pl", "perl")]
    [InlineData(ScriptLanguage.Lua, "main.lua", "lua")]
    [InlineData(ScriptLanguage.R, "main.R", "Rscript")]
    [InlineData(ScriptLanguage.Julia, "main.jl", "julia")]
    [InlineData(ScriptLanguage.Elixir, "main.exs", "elixir")]
    [InlineData(ScriptLanguage.Nushell, "main.nu", "nu")]
    [InlineData(ScriptLanguage.Ansible, "main.yml", "ansible-playbook")]
    public void Build_ShouldStartEachLanguageWithItsInterpreter(ScriptLanguage language, string mainFile, string tool)
    {
        var plan = Build(new ScriptJobData { Language = language, Code = "x", Arguments = ["a b"] });

        plan.MainFile.Should().Be(mainFile);
        plan.Steps.Should().ContainSingle();
        plan.Steps[0].Tool.Should().Be(tool);
        plan.Steps[0].Arguments.Should().Contain(mainFile).And.EndWith("a b");
    }

    [Fact]
    public void Build_Node_ShouldInstallPackagesIntoTheWorkFolder()
    {
        var plan = Build(new ScriptJobData { Language = ScriptLanguage.Node, Code = "x", Dependencies = ["lodash@4", "@scope/pkg@1.0.0"] });

        plan.Steps[0].Tool.Should().Be("npm");
        plan.Steps[0].Arguments.Should().ContainInOrder("install", "--prefix", "/work", "--", "lodash@4", "@scope/pkg@1.0.0");
    }

    [Fact]
    public void Build_CSharp_ShouldTurnOffNativePublishing_SoReflectionBasedJsonWorks()
    {
        var plan = Build(new ScriptJobData { Language = ScriptLanguage.CSharp, Code = "Console.WriteLine(1);" });

        plan.Files["main.cs"].Should().Be("#:property PublishAot=false\nConsole.WriteLine(1);");
    }

    [Fact]
    public void Build_CSharp_ShouldKeepTheScriptsOwnPublishAot_AndItsShebangFirst()
    {
        Build(new ScriptJobData { Language = ScriptLanguage.CSharp, Code = "#:property PublishAot=true\nConsole.WriteLine(1);" })
            .Files["main.cs"].Should().Be("#:property PublishAot=true\nConsole.WriteLine(1);");

        Build(new ScriptJobData { Language = ScriptLanguage.CSharp, Code = "#!/usr/bin/env dotnet\nConsole.WriteLine(1);" })
            .Files["main.cs"].Should().Be("#!/usr/bin/env dotnet\n#:property PublishAot=false\nConsole.WriteLine(1);");
    }

    [Fact]
    public void Build_CSharp_ShouldTurnDependenciesIntoPackageDirectives()
    {
        var plan = Build(new ScriptJobData { Language = ScriptLanguage.CSharp, Code = "Console.WriteLine(1);", Dependencies = ["Humanizer@2.14.1", "Newtonsoft.Json"] });

        plan.Files["main.cs"].Should().Be("#:property PublishAot=false\n#:package Humanizer@2.14.1\n#:package Newtonsoft.Json@*\nConsole.WriteLine(1);");
        plan.Steps.Should().ContainSingle();
        plan.Steps[0].Arguments.Should().Equal("run", "main.cs", "--");
        plan.Environment["DOTNET_CLI_HOME"].Should().Be("/work/.fulow/home");
    }

    [Theory]
    [InlineData(ScriptLanguage.Go, "go", "main.go")]
    [InlineData(ScriptLanguage.Rust, "rustc", "main.rs")]
    public void Build_CompiledLanguage_ShouldBuildThenStartTheProgramWithTheArguments(ScriptLanguage language, string compiler, string mainFile)
    {
        var plan = Build(new ScriptJobData { Language = language, Code = "x", Arguments = ["b.go"] });

        plan.Steps.Should().HaveCount(2);
        plan.Steps[0].Tool.Should().Be(compiler);
        plan.Steps[0].Arguments.Should().EndWith([ScriptPlanBuilder.BuiltProgram, mainFile]);
        plan.Steps[1].Tool.Should().Be(ScriptPlanBuilder.BuiltProgram);
        plan.Steps[1].Arguments.Should().Equal("b.go");
    }

    [Fact]
    public void Build_Rust_ShouldWriteItsCratesIntoAManifest()
    {
        var plan = Build(new ScriptJobData { Language = ScriptLanguage.Rust, Code = "x", Dependencies = ["serde_json@1", "rand"] });

        plan.Files["Cargo.toml"].Should().Contain("serde_json = \"1\"").And.Contain("rand = \"*\"");
        plan.Steps.Select(s => s.Tool).Should().Equal("cargo", "./target/debug/main");
    }

    [Fact]
    public void EveryLanguage_ShouldHaveAMainFileAndAnImage()
    {
        var images = new DockerRunnerOptions().Images;

        foreach (var language in Enum.GetValues<ScriptLanguage>())
        {
            ScriptPlanBuilder.MainFileOf(language).Should().StartWith("main.");
            images.Should().ContainKey(language);
        }
    }

    [Theory]
    [InlineData("Bad Id")]
    [InlineData("Pkg@1.0\n#:property X=1")]
    [InlineData("-Pkg")]
    public void Build_CSharp_ShouldRejectDependenciesThatAreNotPackageIds(string dependency)
    {
        var act = () => Build(new ScriptJobData { Language = ScriptLanguage.CSharp, Code = "x", Dependencies = [dependency] });

        act.Should().Throw<PermanentJobException>();
    }

    [Theory]
    [InlineData("--index-url=https://evil.example/simple")]
    [InlineData("-r requirements.txt")]
    [InlineData("requests ; rm -rf /")]
    public void Build_ShouldRejectDependenciesThatCouldBeReadAsOptions(string dependency)
    {
        var act = () => Build(new ScriptJobData { Language = ScriptLanguage.Python, Code = "x", Dependencies = [dependency] });

        act.Should().Throw<PermanentJobException>();
    }

    [Fact]
    public void Build_ShouldRefuseDependenciesWhenTheWorkerDoesNotAllowThem()
    {
        var act = () => Build(new ScriptJobData { Language = ScriptLanguage.Python, Code = "x", Dependencies = ["requests"] }, new ScriptWorkerOptions { AllowDependencies = false });

        act.Should().Throw<PermanentJobException>().WithMessage("*AllowDependencies*");
    }

    [Theory]
    [InlineData(ScriptLanguage.Bash)]
    [InlineData(ScriptLanguage.PowerShell)]
    public void Build_ShouldRefuseDependenciesForLanguagesWithoutAPackageManager(ScriptLanguage language)
    {
        var act = () => Build(new ScriptJobData { Language = language, Code = "x", Dependencies = ["jq"] });

        act.Should().Throw<PermanentJobException>();
    }

    [Fact]
    public void Build_Commands_ShouldRunLinesAfterDependenciesAndKeepTheCodeFile()
    {
        var plan = Build(new ScriptJobData
        {
            Language = ScriptLanguage.Python,
            Code = "print(1)",
            Dependencies = ["requests"],
            Commands = ["python main.py --flag", "", "echo done"],
        });

        plan.Files.Should().ContainKey("main.py");
        plan.Steps.Should().HaveCount(3);
        plan.Steps[0].Tool.Should().Be("python");
        plan.Steps[1].ShellLine.Should().Be("python main.py --flag");
        plan.Steps[2].ShellLine.Should().Be("echo done");
    }

    [Fact]
    public void Build_ShouldRequireCodeOrCommands()
    {
        var act = () => Build(new ScriptJobData { Language = ScriptLanguage.Python });

        act.Should().Throw<PermanentJobException>();
    }

    [Fact]
    public void Build_ShouldRefuseArgumentsWithCommands()
    {
        var act = () => Build(new ScriptJobData { Language = ScriptLanguage.Sh, Commands = ["echo 1"], Arguments = ["x"] });

        act.Should().Throw<PermanentJobException>();
    }

    [Theory]
    [InlineData("../etc/passwd")]
    [InlineData("/etc/passwd")]
    [InlineData(".fulow/run.sh")]
    [InlineData("data/../../x")]
    [InlineData("data/.hidden")]
    [InlineData("main.py")]
    [InlineData("outputs.json")]
    [InlineData("a b.txt")]
    public void Build_ShouldRejectUnsafeInputFilePaths(string path)
    {
        var act = () => Build(new ScriptJobData { Language = ScriptLanguage.Python, Code = "x", InputFiles = new() { [path] = "content" } });

        act.Should().Throw<PermanentJobException>();
    }

    [Fact]
    public void Build_ShouldAcceptInputFilesInFolders()
    {
        var plan = Build(new ScriptJobData { Language = ScriptLanguage.Python, Code = "x", InputFiles = new() { ["data/input.csv"] = "a,b", ["config.json"] = "{}" } });

        plan.Files.Should().ContainKeys("data/input.csv", "config.json", "main.py");
    }

    [Fact]
    public void Build_ShouldRejectAFileThatIsAlsoAFolder()
    {
        var act = () => Build(new ScriptJobData { Language = ScriptLanguage.Python, Code = "x", InputFiles = new() { ["data"] = "1", ["data/x.csv"] = "2" } });

        act.Should().Throw<PermanentJobException>();
    }

    [Fact]
    public void Build_ShouldEnforceTheInputSizeLimit()
    {
        var act = () => Build(new ScriptJobData { Language = ScriptLanguage.Python, Code = new string('x', 200) }, new ScriptWorkerOptions { MaxInputBytes = 100 });

        act.Should().Throw<PermanentJobException>().WithMessage("*limit*");
    }

    [Theory]
    [InlineData("FULOW_OUTPUTS_FILE")]
    [InlineData("1ABC")]
    [InlineData("A-B")]
    [InlineData("")]
    public void Build_ShouldRejectReservedOrInvalidVariableNames(string name)
    {
        var act = () => Build(new ScriptJobData { Language = ScriptLanguage.Python, Code = "x", Environment = new() { [name] = "v" } });

        act.Should().Throw<PermanentJobException>();
    }

    [Fact]
    public void Build_ShouldPassJobVariablesThrough()
    {
        var plan = Build(new ScriptJobData { Language = ScriptLanguage.Python, Code = "x", Environment = new() { ["API_TOKEN"] = "secret-value", ["EMPTY"] = null } });

        plan.Environment["API_TOKEN"].Should().Be("secret-value");
        plan.Environment["EMPTY"].Should().BeEmpty();
    }

    [Fact]
    public void Build_ProcessRunner_ShouldUseNativePathsAndKeepHome()
    {
        var workDir = Path.Combine(Path.GetTempPath(), "fulow-scripts", "run1");

        var plan = ScriptPlanBuilder.Build(new ScriptJobData { Language = ScriptLanguage.Python, Code = "x" }, new ScriptWorkerOptions(), workDir, posix: false, isContainer: false);

        plan.OutputsFile.Should().Be(Path.Combine(workDir, "outputs.json"));
        plan.Environment.Should().NotContainKey("HOME");
    }

    [Fact]
    public void RenderShellScript_ShouldQuoteProgramArgumentsAndKeepCommandLines()
    {
        var plan = Build(new ScriptJobData { Language = ScriptLanguage.Python, Code = "x", Arguments = ["it's", "$(rm -rf /)", "a b"] });

        var script = ScriptPlanBuilder.RenderShellScript(plan);

        script.Should().Be("set -e\ncd '/work'\n'python' 'main.py' 'it'\\''s' '$(rm -rf /)' 'a b'\n");

        var commands = Build(new ScriptJobData { Language = ScriptLanguage.Sh, Commands = ["echo \"$HOME\" | wc -c"] });

        ScriptPlanBuilder.RenderShellScript(commands).Should().EndWith("echo \"$HOME\" | wc -c\n");
    }

    [Theory]
    [InlineData("plain", "'plain'")]
    [InlineData("", "''")]
    [InlineData("a'b", "'a'\\''b'")]
    public void ShellQuote_ShouldWrapInSingleQuotes(string value, string expected) => ScriptPlanBuilder.ShellQuote(value).Should().Be(expected);

    [Fact]
    public async Task WorkDirArchive_ShouldHoldFilesRunScriptAndWritableFolders()
    {
        var plan = Build(new ScriptJobData { Language = ScriptLanguage.Python, Code = "print(1)", InputFiles = new() { ["data/in.csv"] = "a" } });

        using var archive = WorkDirArchive.Build(plan, "set -e\n");
        await using var reader = new TarReader(archive);
        var entries = new Dictionary<string, TarEntry>();

        while (await reader.GetNextEntryAsync(copyData: true) is { } entry)
            entries[entry.Name] = entry;

        entries.Keys.Should().Contain(["work/", "work/data/", "work/.fulow/", "work/.fulow/deps/", "work/.fulow/home/", "work/main.py", "work/data/in.csv", "work/.fulow/run.sh"]);
        entries["work/"].Mode.Should().HaveFlag(UnixFileMode.OtherWrite);
        entries["work/.fulow/run.sh"].Mode.Should().HaveFlag(UnixFileMode.UserExecute);

        using var text = new StreamReader(entries["work/main.py"].DataStream!);
        (await text.ReadToEndAsync()).Should().Be("print(1)");
    }

    [Fact]
    public async Task ReadSingleFileAsync_ShouldReadTheFileAndEnforceTheLimit()
    {
        var plan = Build(new ScriptJobData { Language = ScriptLanguage.Sh, Code = "echo 1" });

        using (var archive = WorkDirArchive.Build(plan, "run"))
        {
            // The first regular file in the archive is the code.
            (await WorkDirArchive.ReadSingleFileAsync(archive, 100, CancellationToken.None)).Should().Be("echo 1");
        }

        using (var archive = WorkDirArchive.Build(plan, "run"))
        {
            var act = () => WorkDirArchive.ReadSingleFileAsync(archive, 3, CancellationToken.None);

            await act.Should().ThrowAsync<InvalidDataException>();
        }
    }

    [Fact]
    public async Task ReadSingleFileAsync_ShouldReadANonSeekableChunkedStream()
    {
        var bytes = OutputsArchive("{\"total\":42,\"name\":\"" + new string('x', 3000) + "\"}");

        // Docker sends the archive as a chunked HTTP stream that cannot seek and returns a few bytes per read.
        using var stream = new ChunkedStream(bytes, chunkSize: 7, throwAtEnd: false);

        var text = await WorkDirArchive.ReadSingleFileAsync(stream, 64 * 1024, CancellationToken.None);

        text.Should().StartWith("{\"total\":42,").And.EndWith("\"}");
    }

    [Fact]
    public async Task ReadSingleFileAsync_ShouldKeepTheData_WhenTheStreamEndsWithEndOfStream()
    {
        var bytes = OutputsArchive("{\"ok\":true}");

        using var stream = new ChunkedStream(bytes, chunkSize: 100, throwAtEnd: true);

        (await WorkDirArchive.ReadSingleFileAsync(stream, 1024, CancellationToken.None)).Should().Be("{\"ok\":true}");
    }

    [Fact]
    public async Task ReadSingleFileAsync_ShouldStopBuffering_PastTheLimitAndTheTarOverhead()
    {
        var bytes = OutputsArchive(new string('x', 200 * 1024));

        using var stream = new ChunkedStream(bytes, chunkSize: 4096, throwAtEnd: false);

        var act = () => WorkDirArchive.ReadSingleFileAsync(stream, 1024, CancellationToken.None);

        await act.Should().ThrowAsync<InvalidDataException>();
        stream.Position.Should().BeLessThan(bytes.Length, "the copy stops once the limit is passed");
    }

    private static byte[] OutputsArchive(string content)
    {
        using var stream = new MemoryStream();

        using (var writer = new TarWriter(stream, TarEntryFormat.Pax, leaveOpen: true))
        {
            writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "outputs.json")
            {
                DataStream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(content)),
            });
        }

        return stream.ToArray();
    }

    /// <summary>
    /// A forward-only stream that hands out at most <c>chunkSize</c> bytes per read, like the chunked HTTP stream of
    /// the Docker API; with <c>throwAtEnd</c> it ends with <see cref="EndOfStreamException"/> instead of 0.
    /// </summary>
    private sealed class ChunkedStream(byte[] data, int chunkSize, bool throwAtEnd) : Stream
    {
        private int _position;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => _position;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_position >= data.Length)
                return throwAtEnd ? throw new EndOfStreamException("Attempted to read past the end of the stream.") : 0;

            var n = Math.Min(Math.Min(count, chunkSize), data.Length - _position);

            Array.Copy(data, _position, buffer, offset, n);
            _position += n;

            return n;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
