using FluentAssertions;
using Fulow.Application.Features.Apps;
using Fulow.Application.Features.Workflows;
using Fulow.Application.Features.Workflows.WorkflowTriggers;
using Fulow.Application.Utils.Models.Options;
using Fulow.Domain;
using Fulow.Infrastructure.Services.Secrets;
using Moq;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace Fulow.UnitTests.ApplicationTests.Apps;

[Trait("Application Unit Tests", "The address of an app and the field order of input schemas.")]
public class AppAddressAndSchemaOrderTests
{
    private static AesGcmSecretCipher Cipher(string key = null)
    {
        var options = new SecretsOptions { Database = new DatabaseSecretsOptions { EncryptionKey = key ?? Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)) } };

        return new AesGcmSecretCipher(Mock.Of<Microsoft.Extensions.Options.IOptionsMonitor<SecretsOptions>>(m => m.CurrentValue == options));
    }

    [Fact]
    public void Address_ShouldBeReadBackForTheSameApp()
    {
        var cipher = Cipher();
        var app = new FulowApp { Id = Guid.NewGuid() };
        var token = WorkflowTriggerToken.Create();

        AppAddress.Set(app, token, cipher);

        app.TokenHash.Should().Be(WorkflowTriggerToken.Hash(token));
        app.TokenCipher.Should().NotBeNullOrEmpty().And.NotContain(token);
        AppAddress.Read(app, cipher).Should().Be(token);
        AppDto.From(app, cipher).Path.Should().Be($"/a/{token}");
    }

    [Fact]
    public void Address_ShouldNotBeReadForAnotherAppOrAnOldToken()
    {
        var cipher = Cipher();
        var app = new FulowApp { Id = Guid.NewGuid() };

        AppAddress.Set(app, WorkflowTriggerToken.Create(), cipher);

        // Copied to another row: bound to the app it was made for.
        var other = new FulowApp { Id = Guid.NewGuid(), TokenHash = app.TokenHash, TokenCipher = app.TokenCipher, TokenKeyId = app.TokenKeyId };
        AppAddress.Read(other, cipher).Should().BeNull();

        // The hash changed without the cipher: the kept token no longer opens the app.
        app.TokenHash = WorkflowTriggerToken.Hash(WorkflowTriggerToken.Create());
        AppAddress.Read(app, cipher).Should().BeNull();
    }

    [Fact]
    public void Address_ShouldKeepOnlyTheHashWithoutAKey()
    {
        var cipher = Cipher(string.Empty);
        var app = new FulowApp { Id = Guid.NewGuid() };

        AppAddress.Set(app, WorkflowTriggerToken.Create(), cipher);

        app.TokenHash.Should().NotBeNullOrEmpty();
        app.TokenCipher.Should().BeNull();
        AppDto.From(app, cipher).Path.Should().BeNull();
    }

    [Fact]
    public void SchemaOrder_ShouldWriteTheAuthorsOrder()
    {
        var schema = JsonNode.Parse("""{ "type": "object", "properties": { "customer": {}, "count": {}, "priority": {} } }""").AsObject();

        InputSchemaOrder.Keep(schema)["x-order"]!.AsArray().Select(n => n!.GetValue<string>()).Should().Equal("customer", "count", "priority");
    }

    [Fact]
    public void SchemaOrder_ShouldKeepTheStoredOrderOfASchemaReadFromTheDatabase()
    {
        // jsonb keeps shorter keys first; the stored order is the author's.
        var schema = JsonNode.Parse("""{ "properties": { "count": {}, "customer": {}, "priority": {} }, "x-order": ["customer", "count", "priority"] }""").AsObject();

        InputSchemaOrder.Keep(schema)["x-order"]!.AsArray().Select(n => n!.GetValue<string>()).Should().Equal("customer", "count", "priority");
    }

    [Fact]
    public void SchemaOrder_ShouldTakeANewOrderAndAddNewFields()
    {
        // Reordered by the author (not the database order): the stale order is replaced.
        var reordered = JsonNode.Parse("""{ "properties": { "priority": {}, "customer": {}, "count": {} }, "x-order": ["customer", "count", "priority"] }""").AsObject();
        InputSchemaOrder.Keep(reordered)["x-order"]!.AsArray().Select(n => n!.GetValue<string>()).Should().Equal("priority", "customer", "count");

        // Read from the database with a field added since: the new field goes last.
        var added = JsonNode.Parse("""{ "properties": { "a": {}, "count": {}, "customer": {} }, "x-order": ["customer", "count"] }""").AsObject();
        InputSchemaOrder.Keep(added)["x-order"]!.AsArray().Select(n => n!.GetValue<string>()).Should().Equal("customer", "count", "a");
    }

    [Fact]
    public void SchemaOrder_ShouldDropTheOrderOfASingleField()
    {
        var schema = JsonNode.Parse("""{ "properties": { "only": {} }, "x-order": ["only"] }""").AsObject();

        InputSchemaOrder.Keep(schema).ContainsKey("x-order").Should().BeFalse();
        InputSchemaOrder.Keep(null).Should().BeNull();
    }

    [Fact]
    public void DatabaseOrder_ShouldPutShorterKeysFirstThenCompareBytes()
    {
        InputSchemaOrder.InDatabaseOrder(["a", "b", "aa", "count", "customer", "priority"]).Should().BeTrue();
        InputSchemaOrder.InDatabaseOrder(["customer", "count"]).Should().BeFalse();
        InputSchemaOrder.InDatabaseOrder(["b", "a"]).Should().BeFalse();
    }
}
