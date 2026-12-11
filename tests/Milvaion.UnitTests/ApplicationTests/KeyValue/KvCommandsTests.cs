using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Milvaion.Application.Features.KeyValue;
using Milvaion.Application.Interfaces;
using Milvaion.Application.KeyValue;
using Milvasoft.Milvaion.Sdk.Domain;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using Milvaion.Domain;
using Milvaion.Domain.Enums;
using Milvaion.Application.Utils.Constants;
using Moq;
using System.Security.Claims;
using System.Text.Json.Nodes;

namespace Milvaion.UnitTests.ApplicationTests.KeyValue;

public class KvCommandsTests
{
    private const int _project = 7;

    private static Mock<IProjectContext> Project(ProjectScopeKind kind = ProjectScopeKind.Resolved)
    {
        var context = new Mock<IProjectContext>();

        context.SetupGet(c => c.Kind).Returns(kind);
        context.SetupGet(c => c.ProjectId).Returns(_project);

        return context;
    }

    private static IHttpContextAccessor Caller(string name)
    {
        var accessor = new Mock<IHttpContextAccessor>();

        accessor.SetupGet(a => a.HttpContext).Returns(name == null ? null : new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, name)], "test")) });

        return accessor.Object;
    }

    private static KvEntry Entry(long version = 1, string value = "42") => new() { Id = Guid.NewGuid(), ProjectId = _project, Namespace = "default", Key = "k", Value = value, ValueType = KvValueType.Number, Size = value.Length, Version = version, CreationDate = DateTime.UtcNow };

    #region Validators

    [Theory]
    [InlineData(null, "last-id", true)]
    [InlineData("orders", "a.b_c-d:e/f@g", true)]
    [InlineData("Orders", "k", true)]
    [InlineData("  orders ", "k", true)]
    [InlineData("a", "9starts-with-digit", true)]
    [InlineData(null, "", false)]
    [InlineData(null, null, false)]
    [InlineData(null, "   ", false)]
    [InlineData(null, "-dash-first", false)]
    [InlineData(null, "has space", false)]
    [InlineData(null, "semi;colon", false)]
    [InlineData(null, "ünicode", false)]
    [InlineData(null, "../etc/passwd", false)]
    [InlineData(null, "null\0byte", false)]
    [InlineData("bad ns", "k", false)]
    [InlineData("-ns", "k", false)]
    [InlineData("ns/with/slash", "k", false)]
    [InlineData("ns:colon", "k", false)]
    public void Validators_ShouldAcceptOnlyValidNamespacesAndKeys(string ns, string key, bool valid)
    {
        new SetKvEntryCommandValidator().Validate(new SetKvEntryCommand { Namespace = ns, Key = key }).IsValid.Should().Be(valid);
        new IncrementKvEntryCommandValidator().Validate(new IncrementKvEntryCommand { Namespace = ns, Key = key }).IsValid.Should().Be(valid);
        new DeleteKvEntryCommandValidator().Validate(new DeleteKvEntryCommand { Namespace = ns, Key = key }).IsValid.Should().Be(valid);
    }

    [Fact]
    public void Validators_ShouldEnforceTheLengthLimits()
    {
        var validator = new SetKvEntryCommandValidator();

        validator.Validate(new SetKvEntryCommand { Key = new string('a', 200) }).IsValid.Should().BeTrue();
        validator.Validate(new SetKvEntryCommand { Key = new string('a', 201) }).IsValid.Should().BeFalse();
        validator.Validate(new SetKvEntryCommand { Namespace = new string('n', 100), Key = "k" }).IsValid.Should().BeTrue();
        validator.Validate(new SetKvEntryCommand { Namespace = new string('n', 101), Key = "k" }).IsValid.Should().BeFalse();
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData(0L, true)]
    [InlineData(1L, true)]
    [InlineData(KvRules.MaxTtlSeconds, true)]
    [InlineData(KvRules.MaxTtlSeconds + 1, false)]
    [InlineData(-1L, false)]
    public void SetValidator_ShouldBoundTheTtl(long? ttl, bool valid)
        => new SetKvEntryCommandValidator().Validate(new SetKvEntryCommand { Key = "k", TtlSeconds = ttl }).IsValid.Should().Be(valid);

    [Theory]
    [InlineData(null, true)]
    [InlineData(0L, true)]
    [InlineData(99L, true)]
    [InlineData(-1L, false)]
    public void SetValidator_ShouldRefuseNegativeExpectedVersions(long? version, bool valid)
        => new SetKvEntryCommandValidator().Validate(new SetKvEntryCommand { Key = "k", ExpectedVersion = version }).IsValid.Should().Be(valid);

    [Theory]
    [InlineData(null, true)]
    [InlineData(KvRules.MaxTtlSeconds + 1, false)]
    [InlineData(-5L, false)]
    public void IncrementValidator_ShouldBoundTheTtl(long? ttl, bool valid)
        => new IncrementKvEntryCommandValidator().Validate(new IncrementKvEntryCommand { Key = "k", TtlSeconds = ttl }).IsValid.Should().Be(valid);

    [Fact]
    public void Validators_ShouldExplainTheKeyRule()
    {
        var result = new SetKvEntryCommandValidator().Validate(new SetKvEntryCommand { Key = "bad key" });

        result.Errors.Should().ContainSingle().Which.ErrorMessage.Should().Contain("1 to 200").And.Contain("namespace");
    }

    #endregion

    #region Handlers without a project

    public static IEnumerable<object[]> UnresolvedKinds => Enum.GetValues<ProjectScopeKind>().Where(k => k != ProjectScopeKind.Resolved).Select(k => new object[] { k });

    [Theory]
    [MemberData(nameof(UnresolvedKinds))]
    public async Task EveryHandler_ShouldAskForAProject_WhenNoneIsResolved(ProjectScopeKind kind)
    {
        var store = new Mock<IKvStore>(MockBehavior.Strict);
        var context = Project(kind).Object;

        var responses = new[]
        {
            await new GetKvEntryQueryHandler(store.Object, context).Handle(new GetKvEntryQuery { Key = "k" }, default),
            await new SetKvEntryCommandHandler(store.Object, context, Caller("u")).Handle(new SetKvEntryCommand { Key = "k" }, default),
            await new IncrementKvEntryCommandHandler(store.Object, context, Caller("u")).Handle(new IncrementKvEntryCommand { Key = "k" }, default),
            await new DeleteKvEntryCommandHandler(store.Object, context).Handle(new DeleteKvEntryCommand { Key = "k" }, default),
        };

        responses.Should().OnlyContain(r => !r.IsSuccess && r.Messages.Any(m => m.Message == "Select a project first."));
        store.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Handlers_WithANullProjectContext_ShouldAskForAProject()
    {
        var store = new Mock<IKvStore>(MockBehavior.Strict);

        (await new GetKvEntryQueryHandler(store.Object, null).Handle(new GetKvEntryQuery { Key = "k" }, default)).IsSuccess.Should().BeFalse();
        (await new DeleteKvEntryCommandHandler(store.Object, null).Handle(new DeleteKvEntryCommand { Key = "k" }, default)).IsSuccess.Should().BeFalse();
    }

    #endregion

    #region Handlers and the store

    [Fact]
    public async Task Get_ShouldReturnTheEntryOfTheCurrentProject()
    {
        var store = new Mock<IKvStore>();

        store.Setup(s => s.GetAsync(_project, "orders", "k", It.IsAny<CancellationToken>())).ReturnsAsync(new KvResult(KvOutcome.Ok, Entry(value: "{\"a\":1}")));

        var response = await new GetKvEntryQueryHandler(store.Object, Project().Object).Handle(new GetKvEntryQuery { Namespace = "orders", Key = "k" }, default);

        response.IsSuccess.Should().BeTrue();
        response.Data.Value!["a"]!.GetValue<int>().Should().Be(1);
        response.Data.Version.Should().Be(1);
    }

    [Fact]
    public async Task Get_OfAMissingKey_ShouldCarryTheNotFoundPrefixTheSdkReads()
    {
        var store = new Mock<IKvStore>();

        store.Setup(s => s.GetAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(new KvResult(KvOutcome.NotFound, null, "There is no key 'k'."));

        var response = await new GetKvEntryQueryHandler(store.Object, Project().Object).Handle(new GetKvEntryQuery { Key = "k" }, default);

        response.IsSuccess.Should().BeFalse();
        response.Data.Should().BeNull();
        response.Messages.Single().Message.Should().Be("NotFound: There is no key 'k'.");
    }

    [Fact]
    public async Task Set_ShouldPassTheCommandToTheStore_WithTheCallerName()
    {
        var store = new Mock<IKvStore>();
        KvWrite sent = null;

        store.Setup(s => s.SetAsync(_project, It.IsAny<KvWrite>(), It.IsAny<CancellationToken>())).Callback<int, KvWrite, CancellationToken>((_, w, _) => sent = w).ReturnsAsync(new KvResult(KvOutcome.Ok, Entry(2)));

        var response = await new SetKvEntryCommandHandler(store.Object, Project().Object, Caller("alice"))
            .Handle(new SetKvEntryCommand { Namespace = "orders", Key = "k", Value = JsonValue.Create(5), TtlSeconds = 60, ExpectedVersion = 1 }, default);

        response.IsSuccess.Should().BeTrue();
        response.Data.Version.Should().Be(2);
        sent.Namespace.Should().Be("orders");
        sent.Key.Should().Be("k");
        sent.TtlSeconds.Should().Be(60);
        sent.ExpectedVersion.Should().Be(1);
        sent.UpdatedBy.Should().Be("alice");
    }

    [Fact]
    public async Task Set_WithoutAnAuthenticatedCaller_ShouldBeWrittenBySystem()
    {
        var store = new Mock<IKvStore>();
        KvWrite sent = null;

        store.Setup(s => s.SetAsync(It.IsAny<int>(), It.IsAny<KvWrite>(), It.IsAny<CancellationToken>())).Callback<int, KvWrite, CancellationToken>((_, w, _) => sent = w).ReturnsAsync(new KvResult(KvOutcome.Ok, Entry()));

        await new SetKvEntryCommandHandler(store.Object, Project().Object, Caller(null)).Handle(new SetKvEntryCommand { Key = "k" }, default);
        sent.UpdatedBy.Should().Be(GlobalConstant.SystemUsername);

        await new SetKvEntryCommandHandler(store.Object, Project().Object, null).Handle(new SetKvEntryCommand { Key = "k" }, default);
        sent.UpdatedBy.Should().Be(GlobalConstant.SystemUsername);
    }

    [Fact]
    public async Task Set_ThatConflicts_ShouldReturnTheCurrentEntryAndTheConflictPrefix()
    {
        var store = new Mock<IKvStore>();

        store.Setup(s => s.SetAsync(It.IsAny<int>(), It.IsAny<KvWrite>(), It.IsAny<CancellationToken>())).ReturnsAsync(new KvResult(KvOutcome.VersionConflict, Entry(5), "The entry is at version 5."));

        var response = await new SetKvEntryCommandHandler(store.Object, Project().Object, Caller("u")).Handle(new SetKvEntryCommand { Key = "k", ExpectedVersion = 1 }, default);

        response.IsSuccess.Should().BeFalse();
        response.Messages.Single().Message.Should().Be("VersionConflict: The entry is at version 5.");
        response.Data.Version.Should().Be(5);
    }

    [Fact]
    public async Task Set_ThatTheStoreRefuses_ShouldReturnItsMessageWithoutAPrefix()
    {
        var store = new Mock<IKvStore>();

        store.Setup(s => s.SetAsync(It.IsAny<int>(), It.IsAny<KvWrite>(), It.IsAny<CancellationToken>())).ReturnsAsync(new KvResult(KvOutcome.Invalid, null, "The value is larger than 256 KB."));

        var response = await new SetKvEntryCommandHandler(store.Object, Project().Object, Caller("u")).Handle(new SetKvEntryCommand { Key = "k" }, default);

        response.IsSuccess.Should().BeFalse();
        response.Messages.Single().Message.Should().Be("The value is larger than 256 KB.");
        response.Data.Should().BeNull();
    }

    [Theory]
    [InlineData(null, 1)]
    [InlineData(2.5, 2.5)]
    [InlineData(-3.0, -3.0)]
    public async Task Increment_ShouldAddOneByDefault_AndPassTheTtlAndCaller(double? by, double expected)
    {
        var store = new Mock<IKvStore>();

        store.Setup(s => s.IncrementAsync(_project, "c", "hits", (decimal)expected, 90, "bob", It.IsAny<CancellationToken>())).ReturnsAsync(new KvResult(KvOutcome.Ok, Entry())).Verifiable();

        var response = await new IncrementKvEntryCommandHandler(store.Object, Project().Object, Caller("bob"))
            .Handle(new IncrementKvEntryCommand { Namespace = "c", Key = "hits", By = by == null ? null : (decimal)by, TtlSeconds = 90 }, default);

        response.IsSuccess.Should().BeTrue();
        store.Verify();
    }

    [Fact]
    public async Task Increment_OfANonNumber_ShouldFail()
    {
        var store = new Mock<IKvStore>();

        store.Setup(s => s.IncrementAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<decimal>(), It.IsAny<long?>(), It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(new KvResult(KvOutcome.Invalid, null, "Only a number can be incremented."));

        var response = await new IncrementKvEntryCommandHandler(store.Object, Project().Object, Caller("u")).Handle(new IncrementKvEntryCommand { Key = "k" }, default);

        response.IsSuccess.Should().BeFalse();
        response.Messages.Single().Message.Should().Be("Only a number can be incremented.");
    }

    [Fact]
    public async Task Delete_OfAMissingKey_ShouldBeANotFoundError_AndOfAWrongVersionAConflict()
    {
        var store = new Mock<IKvStore>();

        store.SetupSequence(s => s.DeleteAsync(_project, It.IsAny<string>(), "k", It.IsAny<long?>(), It.IsAny<CancellationToken>()))
             .ReturnsAsync(new KvResult(KvOutcome.NotFound, null, "There is no key 'k'."))
             .ReturnsAsync(new KvResult(KvOutcome.VersionConflict, Entry(4), "At version 4."))
             .ReturnsAsync(new KvResult(KvOutcome.Ok, Entry(4)));

        var handler = new DeleteKvEntryCommandHandler(store.Object, Project().Object);

        (await handler.Handle(new DeleteKvEntryCommand { Key = "k" }, default)).Messages.Single().Message.Should().StartWith("NotFound:");

        var conflict = await handler.Handle(new DeleteKvEntryCommand { Key = "k", ExpectedVersion = 1 }, default);
        conflict.Messages.Single().Message.Should().StartWith("VersionConflict:");
        conflict.Data.Version.Should().Be(4);

        (await handler.Handle(new DeleteKvEntryCommand { Key = "k", ExpectedVersion = 4 }, default)).IsSuccess.Should().BeTrue();
    }

    #endregion
}
