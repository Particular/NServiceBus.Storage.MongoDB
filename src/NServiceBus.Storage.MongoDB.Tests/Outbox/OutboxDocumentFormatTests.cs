namespace NServiceBus.Storage.MongoDB.Tests;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Extensibility;
using global::MongoDB.Bson;
using global::MongoDB.Bson.Serialization;
using global::MongoDB.Driver;
using NServiceBus.Outbox;
using NUnit.Framework;

[TestFixture(true)]
[TestFixture(false)]
public class OutboxDocumentFormatTests(bool isDynamicCodeSupported)
{
    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        // Class maps, serializers and providers are process-wide, so each path runs against its own copy of the driver and the persistence.
        loadContext = new IsolatedLoadContext($"{nameof(OutboxDocumentFormatTests)}({isDynamicCodeSupported})", TestContext.CurrentContext.TestDirectory);
        scenarioType = loadContext.LoadFromAssemblyPath(typeof(OutboxDocumentFormatTests).Assembly.Location)
            .GetType(typeof(OutboxDocumentFormatScenario).FullName, throwOnError: true);

        await Invoke(nameof(OutboxDocumentFormatScenario.SetUp), isDynamicCodeSupported);
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        try
        {
            await Invoke(nameof(OutboxDocumentFormatScenario.TearDown));
        }
        finally
        {
            loadContext.Unload();
        }
    }

    [Test]
    public async Task Should_store_and_dispatch_the_established_document_format()
    {
        var result = await Run(nameof(OutboxDocumentFormatScenario.StoreAndDispatch));

        var stored = result["stored"].AsBsonDocument;
        Assert.That(stored.ToBson(), Is.EqualTo(OutboxDocumentFormatScenario.StoredDocument("stored").ToBson()), stored.ToJson());

        var dispatched = result["dispatched"].AsBsonDocument;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(dispatched.Names, Is.EqualTo(new[] { "_id", "Dispatched", "TransportOperations" }));
            Assert.That(dispatched["_id"], Is.EqualTo(stored["_id"]));
            Assert.That(dispatched["Dispatched"].BsonType, Is.EqualTo(BsonType.DateTime));
            Assert.That(dispatched["TransportOperations"].AsBsonArray, Is.Empty);
        }
    }

    [Test]
    public async Task Should_read_and_dispatch_a_document_in_the_established_format()
    {
        var result = await Run(nameof(OutboxDocumentFormatScenario.ReadAndDispatchExisting));

        var dispatched = result["dispatched"].AsBsonDocument;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(result["receivedOperations"].AsInt32, Is.EqualTo(1));
            Assert.That(result["messageId"].AsString, Is.EqualTo("op-1"));
            Assert.That(result["body"].AsString, Is.EqualTo("body"));
            Assert.That(result["option"].AsString, Is.EqualTo("value"));
            Assert.That(result["header"].AsString, Is.EqualTo("value"));
            Assert.That(dispatched["Dispatched"].BsonType, Is.EqualTo(BsonType.DateTime));
            Assert.That(dispatched["TransportOperations"].AsBsonArray, Is.Empty);
            Assert.That(result["operationsAfterDispatch"].AsInt32, Is.Zero);
        }
    }

    [Test]
    public async Task Should_create_the_cleanup_index_on_the_dispatched_element()
    {
        var result = await Run(nameof(OutboxDocumentFormatScenario.CleanupIndex));

        Assert.That(result["key"], Is.EqualTo(new BsonDocument("Dispatched", 1)));
    }

    Task Invoke(string method, params object[] arguments) => (Task)scenarioType.GetMethod(method).Invoke(null, arguments);

    async Task<BsonDocument> Run(string method) =>
        BsonSerializer.Deserialize<BsonDocument>(await (Task<byte[]>)scenarioType.GetMethod(method).Invoke(null, []));

    IsolatedLoadContext loadContext;
    Type scenarioType;
}

static class OutboxDocumentFormatScenario
{
    public static async Task SetUp(bool isDynamicCodeSupported)
    {
        if (!isDynamicCodeSupported)
        {
            NativeAotSimulation.Enable();
        }

        databaseName = $"Test_{DateTime.UtcNow.Ticks.ToString(CultureInfo.InvariantCulture)}";

        await OutboxInstaller.CreateInfrastructureForOutboxTypes(ClientProvider.Client, databaseName, MongoPersistence.DefaultDatabaseSettings,
            CollectionNamingConvention, MongoPersistence.DefaultCollectionSettings, TimeSpan.FromHours(1));

        outboxCollection = ClientProvider.Client.GetDatabase(databaseName)
            .GetCollection<BsonDocument>(CollectionNamingConvention(typeof(OutboxRecord)));
        persister = new OutboxPersister(ClientProvider.Client, "partition", true, databaseName, MongoPersistence.DefaultDatabaseSettings,
            CollectionNamingConvention, MongoPersistence.DefaultCollectionSettings);
        transactionFactory = new OutboxTransactionFactory(ClientProvider.Client, databaseName, MongoPersistence.DefaultDatabaseSettings,
            CollectionNamingConvention, MongoPersistence.DefaultTransactionTimeout);
    }

    public static Task TearDown() => ClientProvider.Client.DropDatabaseAsync(databaseName);

    public static async Task<byte[]> StoreAndDispatch()
    {
        var context = new ContextBag();
        var operation = new TransportOperation("op-1", new Transport.DispatchProperties { ["option"] = "value" }, Encoding.UTF8.GetBytes("body"),
            new Dictionary<string, string> { ["header"] = "value" });

        using (var transaction = await transactionFactory.BeginTransaction(context))
        {
            await persister.Store(new OutboxMessage("stored", [operation]), transaction, context);
            await transaction.Commit();
        }

        var stored = await FindRaw("stored");

        await persister.SetAsDispatched("stored", context);

        return new BsonDocument
        {
            { "stored", stored },
            { "dispatched", await FindRaw("stored") }
        }.ToBson();
    }

    public static async Task<byte[]> ReadAndDispatchExisting()
    {
        var context = new ContextBag();
        await outboxCollection.InsertOneAsync(StoredDocument("existing"));

        var received = await persister.Get("existing", context);
        var operation = received.TransportOperations.First();

        await persister.SetAsDispatched("existing", context);

        return new BsonDocument
        {
            { "receivedOperations", received.TransportOperations.Length },
            { "messageId", operation.MessageId },
            { "body", Encoding.UTF8.GetString(operation.Body.Span) },
            { "option", operation.Options["option"] },
            { "header", operation.Headers["header"] },
            { "dispatched", await FindRaw("existing") },
            { "operationsAfterDispatch", (await persister.Get("existing", context)).TransportOperations.Length }
        }.ToBson();
    }

    public static async Task<byte[]> CleanupIndex()
    {
        var indexes = await (await outboxCollection.Indexes.ListAsync()).ToListAsync();
        var cleanupIndex = indexes.Single(index => index["name"] == OutboxInstaller.OutboxCleanupIndexName);

        return new BsonDocument("key", cleanupIndex["key"]).ToBson();
    }

    public static BsonDocument StoredDocument(string messageId) => new()
    {
        { "_id", new BsonDocument { { "pk", "partition" }, { "mid", messageId } } },
        { "Dispatched", BsonNull.Value },
        {
            "TransportOperations", new BsonArray
            {
                new BsonDocument
                {
                    { "MessageId", "op-1" },
                    { "Options", new BsonArray { new BsonDocument { { "k", "option" }, { "v", "value" } } } },
                    { "Body", new BsonBinaryData(Encoding.UTF8.GetBytes("body")) },
                    { "Headers", new BsonArray { new BsonDocument { { "k", "header" }, { "v", "value" } } } }
                }
            }
        }
    };

    static Task<BsonDocument> FindRaw(string messageId) =>
        outboxCollection.Find(new BsonDocument("_id.mid", messageId)).SingleAsync();

    static string CollectionNamingConvention(Type type) => type.Name.ToLower();

    static string databaseName;
    static IMongoCollection<BsonDocument> outboxCollection;
    static OutboxPersister persister;
    static OutboxTransactionFactory transactionFactory;
}
