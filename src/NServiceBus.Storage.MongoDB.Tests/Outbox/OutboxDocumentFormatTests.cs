namespace NServiceBus.Storage.MongoDB.Tests;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Extensibility;
using global::MongoDB.Bson;
using global::MongoDB.Driver;
using NServiceBus.Outbox;
using NUnit.Framework;

[TestFixture]
public class OutboxDocumentFormatTests
{
    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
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

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await ClientProvider.Client.DropDatabaseAsync(databaseName);

    [Test]
    public async Task Should_store_and_dispatch_the_established_document_format()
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
        Assert.That(stored.ToBson(), Is.EqualTo(StoredDocument("stored").ToBson()), stored.ToJson());

        await persister.SetAsDispatched("stored", context);

        var dispatched = await FindRaw("stored");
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
        var context = new ContextBag();
        await outboxCollection.InsertOneAsync(StoredDocument("existing"));

        var received = await persister.Get("existing", context);

        Assert.That(received, Is.Not.Null);
        var operation = received.TransportOperations.Single();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(operation.MessageId, Is.EqualTo("op-1"));
            Assert.That(Encoding.UTF8.GetString(operation.Body.Span), Is.EqualTo("body"));
            Assert.That(operation.Options["option"], Is.EqualTo("value"));
            Assert.That(operation.Headers["header"], Is.EqualTo("value"));
        }

        await persister.SetAsDispatched("existing", context);

        var dispatched = await FindRaw("existing");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(dispatched["Dispatched"].BsonType, Is.EqualTo(BsonType.DateTime));
            Assert.That(dispatched["TransportOperations"].AsBsonArray, Is.Empty);
            Assert.That((await persister.Get("existing", context)).TransportOperations, Is.Empty);
        }
    }

    [Test]
    public async Task Should_create_the_cleanup_index_on_the_dispatched_element()
    {
        var indexes = await (await outboxCollection.Indexes.ListAsync()).ToListAsync();
        var cleanupIndex = indexes.Single(index => index["name"] == OutboxInstaller.OutboxCleanupIndexName);

        Assert.That(cleanupIndex["key"], Is.EqualTo(new BsonDocument("Dispatched", 1)));
    }

    static BsonDocument StoredDocument(string messageId) => new()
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

    Task<BsonDocument> FindRaw(string messageId) =>
        outboxCollection.Find(new BsonDocument("_id.mid", messageId)).SingleAsync();

    static string CollectionNamingConvention(Type type) => type.Name.ToLower();

    string databaseName;
    IMongoCollection<BsonDocument> outboxCollection;
    OutboxPersister persister;
    OutboxTransactionFactory transactionFactory;
}
