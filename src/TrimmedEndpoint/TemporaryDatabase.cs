using MongoDB.Driver;

sealed class TemporaryDatabase(IMongoClient client) : IAsyncDisposable
{
    public string Name { get; } = $"TrimmedEndpoint_{Guid.NewGuid():N}";

    public async ValueTask DisposeAsync() => await client.DropDatabaseAsync(Name);
}
