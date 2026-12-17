namespace Fulow.IntegrationTests.TestBase;

[CollectionDefinition(nameof(FulowTestCollection))]
public class FulowTestCollection : ICollectionFixture<CustomWebApplicationFactory>;