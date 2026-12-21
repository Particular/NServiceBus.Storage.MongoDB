#nullable enable

namespace NServiceBus.Storage.MongoDB.Tests;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using System.Threading.Tasks;
using Extensibility;
using global::MongoDB.Bson;
using global::MongoDB.Bson.Serialization;
using global::MongoDB.Bson.Serialization.Options;
using global::MongoDB.Bson.Serialization.Serializers;
using global::MongoDB.Driver;
using NServiceBus.Outbox;
using NUnit.Framework;

[TestFixture]
public class OutboxCustomClassMapTests
{
    [Test]
    public async Task Should_use_element_names_from_user_registered_class_maps()
    {
        // BSON class maps are process-wide and ClientProvider registers the default outbox maps, so the scenario loads its own copy of the driver and the persistence.
        var loadContext = new IsolatedLoadContext(TestContext.CurrentContext.TestDirectory);
        var scenarioType = loadContext.LoadFromAssemblyPath(typeof(OutboxCustomClassMapTests).Assembly.Location)
            .GetType(typeof(CustomOutboxClassMapScenario).FullName!, throwOnError: true)!;
        var run = scenarioType.GetMethod(nameof(CustomOutboxClassMapScenario.Run))!;

        var result = BsonDocument.Parse(await (Task<string>)run.Invoke(null, [Environment.GetEnvironmentVariable("NServiceBusStorageMongoDB_ConnectionString")])!);

        var stored = result["stored"].AsBsonDocument;
        var dispatched = result["dispatched"].AsBsonDocument;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(result["usesDefaultClassMap"].AsBoolean, Is.False);
            Assert.That(result["cleanupIndexKey"], Is.EqualTo(new BsonDocument("d", 1)));
            Assert.That(stored["_id"], Is.EqualTo(new BsonDocument { { "p", "partition" }, { "m", "msg-1" } }));
            Assert.That(stored.Names, Is.EquivalentTo(new[] { "_id", "d", "ops" }));
            Assert.That(stored["ops"].AsBsonArray[0].AsBsonDocument.Names, Is.EqualTo(new[] { "i", "o", "b", "h" }));
            Assert.That(result["storedOperations"].AsInt32, Is.EqualTo(1));
            Assert.That(dispatched["_id"], Is.EqualTo(stored["_id"]));
            Assert.That(dispatched.Names, Is.EquivalentTo(new[] { "_id", "d", "ops" }));
            Assert.That(dispatched["d"].BsonType, Is.EqualTo(BsonType.DateTime));
            Assert.That(dispatched["ops"].AsBsonArray, Is.Empty);
            Assert.That(result["dispatchedOperations"].AsInt32, Is.Zero);
        }
    }

    sealed class IsolatedLoadContext(string directory) : AssemblyLoadContext(nameof(OutboxCustomClassMapTests))
    {
        protected override Assembly? Load(AssemblyName assemblyName) =>
            assemblyName.Name is "MongoDB.Bson" or "MongoDB.Driver" or "NServiceBus.Storage.MongoDB"
                ? LoadFromAssemblyPath(Path.Combine(directory, assemblyName.Name + ".dll"))
                : null;
    }
}

static class CustomOutboxClassMapScenario
{
    public static async Task<string> Run(string? connectionString)
    {
        BsonClassMap.RegisterClassMap<OutboxRecordId>(cm =>
        {
            cm.MapMember(x => x.PartitionKey).SetElementName("p");
            cm.MapMember(x => x.MessageId).SetElementName("m");
        });
        BsonClassMap.RegisterClassMap<StorageTransportOperation>(cm =>
        {
            cm.MapMember(x => x.MessageId).SetElementName("i");
            cm.MapMember(x => x.Options).SetElementName("o")
                .SetSerializer(new DictionaryInterfaceImplementerSerializer<Dictionary<string, string>>(DictionaryRepresentation.ArrayOfDocuments));
            cm.MapMember(x => x.Body).SetElementName("b");
            cm.MapMember(x => x.Headers).SetElementName("h")
                .SetSerializer(new DictionaryInterfaceImplementerSerializer<Dictionary<string, string>>(DictionaryRepresentation.ArrayOfDocuments));
        });
        BsonClassMap.RegisterClassMap<OutboxRecord>(cm =>
        {
            cm.MapIdMember(x => x.Id);
            cm.MapMember(x => x.Dispatched).SetElementName("d");
            cm.MapMember(x => x.TransportOperations).SetElementName("ops");
        });

        var usesDefaultClassMap = OutboxStorage.RegisterOutboxClassMappings();

        using var client = string.IsNullOrWhiteSpace(connectionString) ? new MongoClient() : new MongoClient(connectionString);
        var databaseName = $"Test_{DateTime.UtcNow.Ticks.ToString(CultureInfo.InvariantCulture)}";
        string CollectionNamingConvention(Type type) => type.Name.ToLower();

        try
        {
            await OutboxInstaller.CreateInfrastructureForOutboxTypes(client, databaseName, MongoPersistence.DefaultDatabaseSettings, CollectionNamingConvention,
                MongoPersistence.DefaultCollectionSettings, TimeSpan.FromHours(1));

            var persister = new OutboxPersister(client, "partition", true, databaseName, MongoPersistence.DefaultDatabaseSettings,
                CollectionNamingConvention, MongoPersistence.DefaultCollectionSettings);
            var transactionFactory = new OutboxTransactionFactory(client, databaseName, MongoPersistence.DefaultDatabaseSettings,
                CollectionNamingConvention, MongoPersistence.DefaultTransactionTimeout);
            var context = new ContextBag();

            var operation = new TransportOperation("op-1", new Transport.DispatchProperties { ["option"] = "value" }, Encoding.UTF8.GetBytes("body"),
                new Dictionary<string, string> { ["header"] = "value" });
            using (var transaction = await transactionFactory.BeginTransaction(context))
            {
                await persister.Store(new OutboxMessage("msg-1", [operation]), transaction, context);
                await transaction.Commit();
            }

            var database = client.GetDatabase(databaseName);
            var outboxCollection = database.GetCollection<BsonDocument>(CollectionNamingConvention(typeof(OutboxRecord)));
            var storedOperations = (await persister.Get("msg-1", context))?.TransportOperations.Length ?? -1;
            var stored = await outboxCollection.Find(FilterDefinition<BsonDocument>.Empty).SingleAsync();

            await persister.SetAsDispatched("msg-1", context);

            var dispatchedOperations = (await persister.Get("msg-1", context))?.TransportOperations.Length ?? -1;
            var dispatched = await outboxCollection.Find(FilterDefinition<BsonDocument>.Empty).SingleAsync();
            var indexes = await (await outboxCollection.Indexes.ListAsync()).ToListAsync();
            var cleanupIndex = indexes.Find(index => index["name"] == OutboxInstaller.OutboxCleanupIndexName);

            return new BsonDocument
            {
                { "usesDefaultClassMap", usesDefaultClassMap },
                { "cleanupIndexKey", cleanupIndex?["key"] ?? BsonNull.Value },
                { "stored", stored },
                { "storedOperations", storedOperations },
                { "dispatched", dispatched },
                { "dispatchedOperations", dispatchedOperations }
            }.ToJson();
        }
        finally
        {
            await client.DropDatabaseAsync(databaseName);
        }
    }
}
