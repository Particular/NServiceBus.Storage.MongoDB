#nullable enable

namespace NServiceBus.Storage.MongoDB.Tests;

using System;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using Extensibility;
using global::MongoDB.Bson;
using global::MongoDB.Bson.IO;
using global::MongoDB.Bson.Serialization;
using global::MongoDB.Bson.Serialization.Serializers;
using global::MongoDB.Driver;
using NServiceBus.Outbox;
using NUnit.Framework;

[TestFixture]
public class OutboxCustomSerializerTests
{
    [Test]
    public async Task Should_use_a_user_registered_body_serializer([Values] bool isDynamicCodeSupported)
    {
        var result = await RunIsolated(nameof(CustomOutboxSerializerScenario.WithBodySerializer), isDynamicCodeSupported);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result["storedOperation"]["Body"], Is.EqualTo(new BsonString(Convert.ToBase64String(Encoding.UTF8.GetBytes("body")))));
            Assert.That(result["readBody"].AsString, Is.EqualTo("body"));
        }
    }

    [Test]
    public async Task Should_use_a_user_registered_transport_operation_serializer([Values] bool isDynamicCodeSupported)
    {
        var result = await RunIsolated(nameof(CustomOutboxSerializerScenario.WithTransportOperationSerializer), isDynamicCodeSupported);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result["storedOperation"], Is.EqualTo(new BsonDocument { { "id", "op-1" }, { "body", "body" } }));
            Assert.That(result["readMessageId"].AsString, Is.EqualTo("op-1"));
            Assert.That(result["readBody"].AsString, Is.EqualTo("body"));
        }
    }

    // Serializer registrations are process-wide and ClientProvider uses the default ones in the default load context.
    static async Task<BsonDocument> RunIsolated(string scenario, params object[] arguments)
    {
        var loadContext = new IsolatedLoadContext(nameof(OutboxCustomSerializerTests), TestContext.CurrentContext.TestDirectory);
        try
        {
            var scenarioType = loadContext.LoadFromAssemblyPath(typeof(OutboxCustomSerializerTests).Assembly.Location)
                .GetType(typeof(CustomOutboxSerializerScenario).FullName!, throwOnError: true)!;
            var run = scenarioType.GetMethod(scenario, BindingFlags.Public | BindingFlags.Static)!;
            var connectionString = Environment.GetEnvironmentVariable("NServiceBusStorageMongoDB_ConnectionString");

            return BsonDocument.Parse(await (Task<string>)run.Invoke(null, [connectionString, .. arguments])!);
        }
        finally
        {
            loadContext.Unload();
        }
    }
}

static class CustomOutboxSerializerScenario
{
    public static Task<string> WithBodySerializer(string? connectionString, bool isDynamicCodeSupported)
    {
        if (!isDynamicCodeSupported)
        {
            NativeAotSimulation.Enable();
        }

        BsonSerializer.RegisterSerializer(new Base64BodySerializer());
        return StoreAndRead(connectionString);
    }

    public static Task<string> WithTransportOperationSerializer(string? connectionString, bool isDynamicCodeSupported)
    {
        if (!isDynamicCodeSupported)
        {
            NativeAotSimulation.Enable();
        }

        BsonSerializer.RegisterSerializer(new MessageIdAndBodySerializer());
        return StoreAndRead(connectionString);
    }

    static async Task<string> StoreAndRead(string? connectionString)
    {
        _ = OutboxStorage.RegisterOutboxClassMappings();

        using var client = string.IsNullOrWhiteSpace(connectionString) ? new MongoClient() : new MongoClient(connectionString);
        var databaseName = $"Test_{DateTime.UtcNow.Ticks.ToString(CultureInfo.InvariantCulture)}";
        string CollectionNamingConvention(Type type) => type.Name.ToLower();

        try
        {
            var persister = new OutboxPersister(client, "partition", true, databaseName, MongoPersistence.DefaultDatabaseSettings,
                CollectionNamingConvention, MongoPersistence.DefaultCollectionSettings);
            var transactionFactory = new OutboxTransactionFactory(client, databaseName, MongoPersistence.DefaultDatabaseSettings,
                CollectionNamingConvention, MongoPersistence.DefaultTransactionTimeout);
            var context = new ContextBag();

            var operation = new TransportOperation("op-1", [], Encoding.UTF8.GetBytes("body"), []);
            using (var transaction = await transactionFactory.BeginTransaction(context))
            {
                await persister.Store(new OutboxMessage("msg-1", [operation]), transaction, context);
                await transaction.Commit();
            }

            var stored = await client.GetDatabase(databaseName)
                .GetCollection<BsonDocument>(CollectionNamingConvention(typeof(OutboxRecord)))
                .Find(FilterDefinition<BsonDocument>.Empty).SingleAsync();
            var received = (await persister.Get("msg-1", context))!.TransportOperations.Single();

            return new BsonDocument
            {
                { "storedOperation", stored["TransportOperations"].AsBsonArray[0] },
                { "readMessageId", received.MessageId },
                { "readBody", Encoding.UTF8.GetString(received.Body.Span) }
            }.ToJson();
        }
        finally
        {
            await client.DropDatabaseAsync(databaseName);
        }
    }

    sealed class Base64BodySerializer : SerializerBase<ReadOnlyMemory<byte>>
    {
        public override ReadOnlyMemory<byte> Deserialize(BsonDeserializationContext context, BsonDeserializationArgs args) =>
            Convert.FromBase64String(context.Reader.ReadString());

        public override void Serialize(BsonSerializationContext context, BsonSerializationArgs args, ReadOnlyMemory<byte> value) =>
            context.Writer.WriteString(Convert.ToBase64String(value.Span));
    }

    sealed class MessageIdAndBodySerializer : SerializerBase<StorageTransportOperation>
    {
        public override StorageTransportOperation Deserialize(BsonDeserializationContext context, BsonDeserializationArgs args)
        {
            context.Reader.ReadStartDocument();
            var operation = new StorageTransportOperation
            {
                MessageId = context.Reader.ReadString("id"),
                Body = Encoding.UTF8.GetBytes(context.Reader.ReadString("body")),
                Options = [],
                Headers = []
            };
            context.Reader.ReadEndDocument();
            return operation;
        }

        public override void Serialize(BsonSerializationContext context, BsonSerializationArgs args, StorageTransportOperation value)
        {
            context.Writer.WriteStartDocument();
            context.Writer.WriteString("id", value.MessageId);
            context.Writer.WriteString("body", Encoding.UTF8.GetString(value.Body.Span));
            context.Writer.WriteEndDocument();
        }
    }
}
