#nullable enable

namespace NServiceBus.Storage.MongoDB.Tests;

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Extensibility;
using global::MongoDB.Bson;
using global::MongoDB.Bson.IO;
using global::MongoDB.Bson.Serialization;
using global::MongoDB.Bson.Serialization.Conventions;
using global::MongoDB.Bson.Serialization.Options;
using global::MongoDB.Bson.Serialization.Serializers;
using global::MongoDB.Driver;
using NServiceBus.Outbox;
using NUnit.Framework;

[TestFixture]
public class OutboxSerializationCompatibilityTests
{
    [Test]
    public async Task Should_prefer_an_application_provider_for_the_transport_operation()
    {
        var result = await RunIsolated(nameof(OutboxSerializationCompatibilityScenario.ApplicationProviderForTransportOperation), simulateNativeAot: false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result["selected"]["StorageTransportOperation"].AsString, Is.EqualTo(nameof(OutboxSerializationCompatibilityScenario.IdAndBodyOperationSerializer)));
            Assert.That(result["stored"]["TransportOperations"].AsBsonArray[0], Is.EqualTo(new BsonDocument { { "id", "op-1" }, { "body", "body" } }));
            Assert.That(result["received"]["messageId"].AsString, Is.EqualTo("op-1"));
            Assert.That(result["received"]["body"].AsString, Is.EqualTo("body"));
        }
    }

    [Test]
    public async Task Should_prefer_an_application_provider_for_a_member_type()
    {
        var result = await RunIsolated(nameof(OutboxSerializationCompatibilityScenario.ApplicationProviderForBody), simulateNativeAot: false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result["selected"]["ReadOnlyMemory<byte>"].AsString, Is.EqualTo(nameof(OutboxSerializationCompatibilityScenario.Base64BodySerializer)));
            Assert.That(result["selected"]["StorageTransportOperation.Body"].AsString, Is.EqualTo(nameof(OutboxSerializationCompatibilityScenario.Base64BodySerializer)));
            Assert.That(result["stored"]["TransportOperations"].AsBsonArray[0]["Body"], Is.EqualTo(new BsonString(Convert.ToBase64String(Encoding.UTF8.GetBytes("body")))));
            Assert.That(result["received"]["body"].AsString, Is.EqualTo("body"));
        }
    }

    [Test]
    public async Task Should_resolve_element_paths_through_a_custom_document_serializer([Values] bool simulateNativeAot)
    {
        var result = await RunIsolated(nameof(OutboxSerializationCompatibilityScenario.CustomDocumentSerializerWithElementPath), simulateNativeAot);

        var dispatched = result["dispatched"].AsBsonDocument;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(result["selected"]["OutboxRecord"].AsString, Is.EqualTo(nameof(OutboxSerializationCompatibilityScenario.NestedDispatchedOutboxRecordSerializer)));
            Assert.That(result["cleanupIndexKey"], Is.EqualTo(new BsonDocument("meta.dispatched", 1)), result["cleanupIndexKey"].ToJson());
            Assert.That(result["stored"]["meta"], Is.EqualTo(new BsonDocument("dispatched", BsonNull.Value)), result["stored"].ToJson());
            Assert.That(result["received"]["operations"].AsInt32, Is.EqualTo(1));
            Assert.That(result["dispatchError"], Is.EqualTo(BsonNull.Value));
            Assert.That(dispatched.Names, Is.EqualTo(new[] { "_id", "meta", "ops" }));
            Assert.That(dispatched["meta"]["dispatched"].BsonType, Is.EqualTo(BsonType.DateTime));
            Assert.That(dispatched["ops"].AsBsonArray, Is.Empty);
            Assert.That(result["receivedAfterDispatch"]["operations"].AsInt32, Is.Zero);
        }
    }

    [Test]
    public async Task Should_reject_members_a_custom_document_serializer_cannot_resolve([Values] bool simulateNativeAot)
    {
        var result = await RunIsolated(nameof(OutboxSerializationCompatibilityScenario.CustomDocumentSerializerWithoutDispatched), simulateNativeAot);
        var expectedException = simulateNativeAot ? typeof(NotSupportedException) : typeof(global::MongoDB.Driver.Linq.ExpressionNotSupportedException);

        var dispatched = result["dispatched"].AsBsonDocument;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(result["cleanupIndexKey"], Is.EqualTo(new BsonDocument("error", expectedException.FullName)), result["cleanupIndexKey"].ToJson());
            Assert.That(result["dispatchError"], Is.EqualTo(new BsonString(expectedException.FullName)));
            Assert.That(dispatched.Names, Is.EqualTo(new[] { "_id", "meta", "ops" }));
            Assert.That(dispatched["meta"]["dispatched"], Is.EqualTo(BsonNull.Value));
            Assert.That(dispatched["ops"].AsBsonArray, Has.Count.EqualTo(1));
        }
    }

    [Test]
    public async Task Should_keep_the_dictionary_representation_when_a_global_convention_sets_one([Values] bool simulateNativeAot)
    {
        var result = await RunIsolated(nameof(OutboxSerializationCompatibilityScenario.GlobalDictionaryConvention), simulateNativeAot);

        AssertEstablishedFormat(result);
    }

    [Test]
    public async Task Should_keep_the_legacy_id_serializer_when_a_global_convention_sets_one([Values] bool simulateNativeAot)
    {
        var result = await RunIsolated(nameof(OutboxSerializationCompatibilityScenario.GlobalIdConvention), simulateNativeAot);

        AssertEstablishedFormat(result);
        Assert.That(result["selected"]["OutboxRecord.Id"].AsString, Is.EqualTo(nameof(OutboxRecordIdSerializer)));
    }

    [Test]
    public async Task Should_use_a_user_registered_nullable_date_serializer([Values] bool simulateNativeAot)
    {
        var result = await RunIsolated(nameof(OutboxSerializationCompatibilityScenario.UserRegisteredNullableDateSerializer), simulateNativeAot);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result["selected"]["DateTime?"].AsString, Is.EqualTo(nameof(OutboxSerializationCompatibilityScenario.MarkedNullableDateSerializer)));
            Assert.That(result["selected"]["OutboxRecord.Dispatched"].AsString, Is.EqualTo(nameof(OutboxSerializationCompatibilityScenario.MarkedNullableDateSerializer)));
            Assert.That(result["stored"]["Dispatched"], Is.EqualTo(new BsonString(OutboxSerializationCompatibilityScenario.NotDispatched)));
            Assert.That(result["received"]["operations"].AsInt32, Is.EqualTo(1));
            Assert.That(result["dispatched"]["Dispatched"].BsonType, Is.EqualTo(BsonType.DateTime));
            Assert.That(result["receivedAfterDispatch"]["operations"].AsInt32, Is.Zero);
            Assert.That(result["cleanupIndexKey"], Is.EqualTo(new BsonDocument("Dispatched", 1)), result["cleanupIndexKey"].ToJson());
        }
    }

    [Test]
    public async Task Should_use_a_user_registered_id_serializer([Values] bool simulateNativeAot)
    {
        var result = await RunIsolated(nameof(OutboxSerializationCompatibilityScenario.UserRegisteredIdSerializer), simulateNativeAot);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result["selected"]["OutboxRecordId"].AsString, Is.EqualTo(nameof(OutboxSerializationCompatibilityScenario.ShortNamesOutboxRecordIdSerializer)));
            Assert.That(result["selected"]["OutboxRecord.Id"].AsString, Is.EqualTo(nameof(OutboxRecordIdSerializer)));
            Assert.That(result["stored"]["_id"], Is.EqualTo(new BsonDocument { { "p", "partition" }, { "m", "msg-1" } }));
            Assert.That(result["received"]["operations"].AsInt32, Is.EqualTo(1));
            Assert.That(result["dispatched"]["Dispatched"].BsonType, Is.EqualTo(BsonType.DateTime));
            Assert.That(result["receivedAfterDispatch"]["operations"].AsInt32, Is.Zero);
            Assert.That(result["legacyReceived"]["operations"].AsInt32, Is.EqualTo(1));
            Assert.That(result["legacyDispatched"]["Dispatched"].BsonType, Is.EqualTo(BsonType.DateTime));
        }
    }

    [Test]
    public async Task Should_keep_the_established_format_after_repeated_and_concurrent_initialization([Values] bool simulateNativeAot)
    {
        var result = await RunIsolated(nameof(OutboxSerializationCompatibilityScenario.RepeatedAndConcurrentInitialization), simulateNativeAot);

        AssertEstablishedFormat(result);
        var selected = result["selected"];
        using (Assert.EnterMultipleScope())
        {
            Assert.That(selected["OutboxRecord"].AsString, Is.EqualTo("BsonClassMapSerializer`1"));
            Assert.That(selected["OutboxRecordId"].AsString, Is.EqualTo("BsonClassMapSerializer`1"));
            Assert.That(selected["StorageTransportOperation"].AsString, Is.EqualTo("BsonClassMapSerializer`1"));
            Assert.That(selected["StorageTransportOperation[]"].AsString, Is.EqualTo("ArraySerializer`1"));
            Assert.That(selected["OutboxRecord.Id"].AsString, Is.EqualTo(nameof(OutboxRecordIdSerializer)));
            Assert.That(selected["OutboxRecord.Dispatched"].AsString, Is.EqualTo("NullableSerializer`1"));
            Assert.That(selected["OutboxRecord.TransportOperations"].AsString, Is.EqualTo("ArraySerializer`1"));
            Assert.That(selected["StorageTransportOperation.Body"].AsString, Is.EqualTo("ReadonlyMemorySerializer`1"));
            Assert.That(selected["StorageTransportOperation.Options"].AsString, Is.EqualTo("DictionaryInterfaceImplementerSerializer`1"));
            Assert.That(selected["StorageTransportOperation.Headers"].AsString, Is.EqualTo("DictionaryInterfaceImplementerSerializer`1"));
            Assert.That(result["outboxProviderRegistered"].AsBoolean, Is.EqualTo(simulateNativeAot));
        }
    }

    [Test]
    public async Task Should_register_the_outbox_provider_once_under_concurrent_calls()
    {
        var result = await RunIsolated(nameof(OutboxSerializationCompatibilityScenario.ConcurrentProviderRegistration), simulateNativeAot: true);

        Assert.That(result["registrations"].AsInt32, Is.EqualTo(1));
    }

    [Test]
    public async Task Should_use_the_registered_class_maps_without_creating_new_ones_when_dynamic_code_is_not_supported()
    {
        var result = await RunIsolated(nameof(OutboxSerializationCompatibilityScenario.ClassMapsCreatedOnce), simulateNativeAot: true);

        AssertEstablishedFormat(result);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(result["afterRegistration"]["frozen"], Is.EqualTo(new BsonDocument { { "OutboxRecord", true }, { "OutboxRecordId", true }, { "StorageTransportOperation", true } }), result["afterRegistration"].ToJson());
            Assert.That(result["automapped"], Is.EqualTo(new BsonDocument { { "OutboxRecord", 1 }, { "OutboxRecordId", 1 }, { "StorageTransportOperation", 1 } }), result["automapped"].ToJson());
        }
    }

    [Test]
    public async Task Should_render_the_native_aot_definitions_like_linq(
        [Values(
            nameof(OutboxSerializationCompatibilityScenario.RenderWithDefaultClassMaps),
            nameof(OutboxSerializationCompatibilityScenario.RenderWithCustomClassMap),
            nameof(OutboxSerializationCompatibilityScenario.RenderWithElementPath))] string scenario,
        [Values] bool simulateNativeAot)
    {
        var result = await RunIsolated(scenario, simulateNativeAot);

        Assert.That(result["nativeAot"], Is.EqualTo(result["linq"]), result.ToJson());
    }

    [Test]
    public async Task Should_render_element_paths_of_typed_fields_like_linq([Values] bool simulateNativeAot)
    {
        var result = await RunIsolated(nameof(OutboxSerializationCompatibilityScenario.RenderWithTypedElementPaths), simulateNativeAot);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result["nativeAot"], Is.EqualTo(result["linq"]), result.ToJson());
            Assert.That(result["nativeAot"]["filter"].AsBsonDocument.Names, Is.EqualTo(new[] { "meta.id" }), result.ToJson());
            Assert.That(result["nativeAot"]["update"]["$set"], Is.EqualTo(new BsonDocument("state.ops", new BsonArray())), result.ToJson());
        }
    }

    [TestCase(nameof(OutboxSerializationCompatibilityScenario.RenderWithDictionaryDocumentSerializer), "filter", "update", "indexKeys")]
    [TestCase(nameof(OutboxSerializationCompatibilityScenario.RenderWithoutDocumentSerializer), "filter", "update", "indexKeys")]
    [TestCase(nameof(OutboxSerializationCompatibilityScenario.RenderWithoutDispatchedSerializationInfo), "update", "indexKeys")]
    [TestCase(nameof(OutboxSerializationCompatibilityScenario.RenderWithNonGenericIdSerializer), "filter")]
    [TestCase(nameof(OutboxSerializationCompatibilityScenario.RenderWithIdSerializerReportingAnotherValueType), "filter")]
    [TestCase(nameof(OutboxSerializationCompatibilityScenario.RenderWithNestedStringIdSerializer), "filter")]
    [TestCase(nameof(OutboxSerializationCompatibilityScenario.RenderWithListOperationsSerializer), "update")]
    public async Task Should_reject_native_aot_definitions_the_document_serializer_cannot_support(string scenario, params string[] rejectedDefinitions)
    {
        var result = await RunIsolated(scenario, simulateNativeAot: true);

        using (Assert.EnterMultipleScope())
        {
            foreach (var definition in new[] { "filter", "update", "indexKeys" })
            {
                var rendered = result[definition].AsBsonDocument;
                if (rejectedDefinitions.Contains(definition))
                {
                    Assert.That(rendered, Is.EqualTo(new BsonDocument("error", typeof(NotSupportedException).FullName)), definition);
                }
                else
                {
                    Assert.That(rendered.Contains("error"), Is.False, $"{definition}: {rendered.ToJson()}");
                }
            }
        }
    }

    static void AssertEstablishedFormat(BsonDocument result)
    {
        var dispatched = result["dispatched"].AsBsonDocument;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(result["stored"].ToBson(), Is.EqualTo(OutboxDocumentFormatScenario.StoredDocument("msg-1").ToBson()), result["stored"].ToJson());
            Assert.That(result["cleanupIndexKey"], Is.EqualTo(new BsonDocument("Dispatched", 1)), result["cleanupIndexKey"].ToJson());
            Assert.That(result["received"]["operations"].AsInt32, Is.EqualTo(1));
            Assert.That(result["received"]["option"].AsString, Is.EqualTo("value"));
            Assert.That(result["received"]["header"].AsString, Is.EqualTo("value"));
            Assert.That(result["received"]["body"].AsString, Is.EqualTo("body"));
            Assert.That(result["dispatchError"], Is.EqualTo(BsonNull.Value));
            Assert.That(dispatched.Names, Is.EqualTo(new[] { "_id", "Dispatched", "TransportOperations" }));
            Assert.That(dispatched["Dispatched"].BsonType, Is.EqualTo(BsonType.DateTime));
            Assert.That(dispatched["TransportOperations"].AsBsonArray, Is.Empty);
            Assert.That(result["receivedAfterDispatch"]["operations"].AsInt32, Is.Zero);
            Assert.That(result["legacyReceived"]["operations"].AsInt32, Is.EqualTo(1));
            Assert.That(result["legacyReceived"]["option"].AsString, Is.EqualTo("value"));
            Assert.That(result["legacyDispatched"]["Dispatched"].BsonType, Is.EqualTo(BsonType.DateTime));
            Assert.That(result["legacyDispatched"]["TransportOperations"].AsBsonArray, Is.Empty);
        }
    }

    // Serializers, providers, conventions and class maps are process-wide, so each scenario runs against its own copy of the driver and the persistence.
    static async Task<BsonDocument> RunIsolated(string scenario, bool simulateNativeAot)
    {
        var loadContext = new IsolatedLoadContext($"{scenario}({simulateNativeAot})", TestContext.CurrentContext.TestDirectory);
        try
        {
            var scenarioType = loadContext.LoadFromAssemblyPath(typeof(OutboxSerializationCompatibilityTests).Assembly.Location)
                .GetType(typeof(OutboxSerializationCompatibilityScenario).FullName!, throwOnError: true)!;
            var run = scenarioType.GetMethod(scenario, BindingFlags.Public | BindingFlags.Static)!;
            var connectionString = Environment.GetEnvironmentVariable("NServiceBusStorageMongoDB_ConnectionString");

            return BsonSerializer.Deserialize<BsonDocument>(await (Task<byte[]>)run.Invoke(null, [connectionString, simulateNativeAot])!);
        }
        finally
        {
            loadContext.Unload();
        }
    }
}

static class OutboxSerializationCompatibilityScenario
{
    public const string NotDispatched = "not-dispatched";

    public static Task<byte[]> ApplicationProviderForTransportOperation(string? connectionString, bool simulateNativeAot)
    {
        Configure(simulateNativeAot);
        BsonSerializer.RegisterSerializationProvider(new ApplicationProvider(typeof(StorageTransportOperation), new IdAndBodyOperationSerializer()));
        return Exercise(connectionString, includeLegacy: false);
    }

    public static Task<byte[]> ApplicationProviderForBody(string? connectionString, bool simulateNativeAot)
    {
        Configure(simulateNativeAot);
        BsonSerializer.RegisterSerializationProvider(new ApplicationProvider(typeof(ReadOnlyMemory<byte>), new Base64BodySerializer()));
        return Exercise(connectionString, includeLegacy: false);
    }

    public static Task<byte[]> CustomDocumentSerializerWithElementPath(string? connectionString, bool simulateNativeAot)
    {
        Configure(simulateNativeAot);
        BsonSerializer.RegisterSerializer(new NestedDispatchedOutboxRecordSerializer(resolvesDispatched: true));
        return Exercise(connectionString, includeLegacy: false);
    }

    public static Task<byte[]> CustomDocumentSerializerWithoutDispatched(string? connectionString, bool simulateNativeAot)
    {
        Configure(simulateNativeAot);
        BsonSerializer.RegisterSerializer(new NestedDispatchedOutboxRecordSerializer(resolvesDispatched: false));
        return Exercise(connectionString, includeLegacy: false);
    }

    public static Task<byte[]> GlobalDictionaryConvention(string? connectionString, bool simulateNativeAot)
    {
        Configure(simulateNativeAot);
        ConventionRegistry.Register("dictionaries-as-documents", new ConventionPack
        {
            new DelegateMemberMapConvention("dictionaries-as-documents", memberMap =>
            {
                if (memberMap.MemberType == typeof(Dictionary<string, string>))
                {
                    memberMap.SetSerializer(new DictionaryInterfaceImplementerSerializer<Dictionary<string, string>>(DictionaryRepresentation.Document));
                }
            })
        }, _ => true);
        return Exercise(connectionString);
    }

    public static Task<byte[]> GlobalIdConvention(string? connectionString, bool simulateNativeAot)
    {
        Configure(simulateNativeAot);
        ConventionRegistry.Register("short-outbox-record-ids", new ConventionPack
        {
            new DelegateMemberMapConvention("short-outbox-record-ids", memberMap =>
            {
                if (memberMap.MemberType == typeof(OutboxRecordId))
                {
                    memberMap.SetSerializer(new ShortNamesOutboxRecordIdSerializer());
                }
            })
        }, _ => true);
        return Exercise(connectionString);
    }

    public static Task<byte[]> UserRegisteredNullableDateSerializer(string? connectionString, bool simulateNativeAot)
    {
        Configure(simulateNativeAot);
        BsonSerializer.RegisterSerializer(new MarkedNullableDateSerializer());
        return Exercise(connectionString);
    }

    public static Task<byte[]> UserRegisteredIdSerializer(string? connectionString, bool simulateNativeAot)
    {
        Configure(simulateNativeAot);
        BsonSerializer.RegisterSerializer(new ShortNamesOutboxRecordIdSerializer());
        return Exercise(connectionString);
    }

    public static async Task<byte[]> RepeatedAndConcurrentInitialization(string? connectionString, bool simulateNativeAot)
    {
        Configure(simulateNativeAot);
        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(OutboxStorage.RegisterOutboxClassMappings)));
        _ = OutboxStorage.RegisterOutboxClassMappings();
        var result = BsonSerializer.Deserialize<BsonDocument>(await Exercise(connectionString));
        result["outboxProviderRegistered"] = OutboxSerializationProvider.IsRegistered;
        return result.ToBson();
    }

    public static async Task<byte[]> ConcurrentProviderRegistration(string? _, bool _1)
    {
        var registrations = await Task.WhenAll(Enumerable.Range(0, 16).Select(_ => Task.Run(OutboxSerializationProvider.EnsureRegistered)));
        return new BsonDocument("registrations", registrations.Count(registered => registered)).ToBson();
    }

    public static async Task<byte[]> ClassMapsCreatedOnce(string? connectionString, bool simulateNativeAot)
    {
        Configure(simulateNativeAot);
        var automapped = new ConcurrentDictionary<Type, int>();
        ConventionRegistry.Register("count-automapped-class-maps", new ConventionPack
        {
            new DelegateClassMapConvention("count-automapped-class-maps", classMap => automapped.AddOrUpdate(classMap.ClassType, 1, (_, count) => count + 1))
        }, _ => true);

        var result = BsonSerializer.Deserialize<BsonDocument>(await Exercise(connectionString, afterRegistration: () => new BsonDocument("frozen", new BsonDocument
        {
            { nameof(OutboxRecord), RegisteredClassMap(typeof(OutboxRecord)).IsFrozen },
            { nameof(OutboxRecordId), RegisteredClassMap(typeof(OutboxRecordId)).IsFrozen },
            { nameof(StorageTransportOperation), RegisteredClassMap(typeof(StorageTransportOperation)).IsFrozen }
        })));

        result["automapped"] = new BsonDocument
        {
            { nameof(OutboxRecord), automapped.GetValueOrDefault(typeof(OutboxRecord)) },
            { nameof(OutboxRecordId), automapped.GetValueOrDefault(typeof(OutboxRecordId)) },
            { nameof(StorageTransportOperation), automapped.GetValueOrDefault(typeof(StorageTransportOperation)) }
        };
        return result.ToBson();
    }

    public static Task<byte[]> RenderWithDefaultClassMaps(string? _, bool simulateNativeAot)
    {
        Configure(simulateNativeAot);
        return RenderDefinitions();
    }

    public static Task<byte[]> RenderWithCustomClassMap(string? _, bool simulateNativeAot)
    {
        Configure(simulateNativeAot);
        BsonClassMap.RegisterClassMap<OutboxRecord>(classMap =>
        {
            classMap.MapIdMember(record => record.Id);
            classMap.MapMember(record => record.Dispatched).SetElementName("d");
            classMap.MapMember(record => record.TransportOperations).SetElementName("ops");
        });
        return RenderDefinitions();
    }

    public static Task<byte[]> RenderWithElementPath(string? _, bool simulateNativeAot)
    {
        Configure(simulateNativeAot);
        BsonSerializer.RegisterSerializer(new NestedDispatchedOutboxRecordSerializer(resolvesDispatched: true));
        return RenderDefinitions();
    }

    public static Task<byte[]> RenderWithTypedElementPaths(string? _, bool simulateNativeAot)
    {
        RegisterClassMaps(simulateNativeAot);
        return RenderDefinitions(new ConfigurableOutboxRecordSerializer(DefaultMembers()
            .With(nameof(OutboxRecord.Id), info => BsonSerializationInfo.CreateWithPath(["meta", "id"], info.Serializer, info.NominalType))
            .With(nameof(OutboxRecord.TransportOperations), info => BsonSerializationInfo.CreateWithPath(["state", "ops"], info.Serializer, info.NominalType))));
    }

    public static Task<byte[]> RenderWithDictionaryDocumentSerializer(string? _, bool simulateNativeAot)
    {
        RegisterClassMaps(simulateNativeAot);
        return RenderEachNativeAotDefinition(new DictionaryOutboxRecordSerializer(DefaultMembers()));
    }

    public static Task<byte[]> RenderWithoutDocumentSerializer(string? _, bool simulateNativeAot)
    {
        RegisterClassMaps(simulateNativeAot);
        return RenderEachNativeAotDefinition(new OpaqueOutboxRecordSerializer());
    }

    public static Task<byte[]> RenderWithoutDispatchedSerializationInfo(string? _, bool simulateNativeAot)
    {
        RegisterClassMaps(simulateNativeAot);
        var members = DefaultMembers();
        members.Remove(nameof(OutboxRecord.Dispatched));
        return RenderEachNativeAotDefinition(new ConfigurableOutboxRecordSerializer(members));
    }

    public static Task<byte[]> RenderWithNonGenericIdSerializer(string? _, bool simulateNativeAot)
    {
        RegisterClassMaps(simulateNativeAot);
        return RenderEachNativeAotDefinition(new ConfigurableOutboxRecordSerializer(DefaultMembers()
            .With(nameof(OutboxRecord.Id), info => new BsonSerializationInfo(info.ElementName, new NonGenericSerializer(info.Serializer), info.NominalType))));
    }

    public static Task<byte[]> RenderWithIdSerializerReportingAnotherValueType(string? _, bool simulateNativeAot)
    {
        RegisterClassMaps(simulateNativeAot);
        return RenderEachNativeAotDefinition(new ConfigurableOutboxRecordSerializer(DefaultMembers()
            .With(nameof(OutboxRecord.Id), info => new BsonSerializationInfo(info.ElementName, new ObjectValueTypeIdSerializer(), info.NominalType))));
    }

    public static Task<byte[]> RenderWithNestedStringIdSerializer(string? _, bool simulateNativeAot)
    {
        RegisterClassMaps(simulateNativeAot);
        return RenderEachNativeAotDefinition(new ConfigurableOutboxRecordSerializer(DefaultMembers()
            .With(nameof(OutboxRecord.Id), _ => BsonSerializationInfo.CreateWithPath(["meta", "id"], new StringSerializer(), typeof(string)))));
    }

    public static Task<byte[]> RenderWithListOperationsSerializer(string? _, bool simulateNativeAot)
    {
        RegisterClassMaps(simulateNativeAot);
        var operationsSerializer = new EnumerableInterfaceImplementerSerializer<List<StorageTransportOperation>, StorageTransportOperation>(
            BsonSerializer.LookupSerializer<StorageTransportOperation>());
        return RenderEachNativeAotDefinition(new ConfigurableOutboxRecordSerializer(DefaultMembers()
            .With(nameof(OutboxRecord.TransportOperations), info => new BsonSerializationInfo(info.ElementName, operationsSerializer, typeof(List<StorageTransportOperation>)))));
    }

    static void RegisterClassMaps(bool simulateNativeAot)
    {
        Configure(simulateNativeAot);
        _ = OutboxStorage.RegisterOutboxClassMappings();
    }

    static Dictionary<string, BsonSerializationInfo> DefaultMembers()
    {
        var documentSerializer = (IBsonDocumentSerializer)BsonSerializer.LookupSerializer<OutboxRecord>();
        return new[] { nameof(OutboxRecord.Id), nameof(OutboxRecord.Dispatched), nameof(OutboxRecord.TransportOperations) }
            .ToDictionary(member => member, member => documentSerializer.TryGetMemberSerializationInfo(member, out var info) ? info : throw new InvalidOperationException(member));
    }

    static Dictionary<string, BsonSerializationInfo> With(this Dictionary<string, BsonSerializationInfo> members, string member, Func<BsonSerializationInfo, BsonSerializationInfo> replace)
    {
        members[member] = replace(members[member]);
        return members;
    }

    // Renders without a database, so only the definition itself can produce the captured exception.
    static Task<byte[]> RenderEachNativeAotDefinition(IBsonSerializer<OutboxRecord> documentSerializer)
    {
        var args = new RenderArgs<OutboxRecord>(documentSerializer, BsonSerializer.SerializerRegistry);
        var id = new OutboxRecordId { PartitionKey = "partition", MessageId = "msg-1" };

        static BsonDocument Capture(Func<BsonDocument> render)
        {
            try
            {
                return render();
            }
            catch (Exception ex)
            {
                return new BsonDocument("error", ex.GetType().FullName);
            }
        }

        return Task.FromResult(new BsonDocument
        {
            { "filter", Capture(() => OutboxNativeAot.ByOutboxRecordId(id).Render(args)) },
            { "update", Capture(() => OutboxNativeAot.SetAsDispatchedUpdate().Render(args).AsBsonDocument) },
            { "indexKeys", Capture(() => OutboxNativeAot.CleanupIndexKeys().Render(args)) }
        }.ToBson());
    }

    static Task<byte[]> RenderDefinitions()
    {
        _ = OutboxStorage.RegisterOutboxClassMappings();
        return RenderDefinitions(BsonSerializer.LookupSerializer<OutboxRecord>());
    }

    static Task<byte[]> RenderDefinitions(IBsonSerializer<OutboxRecord> documentSerializer)
    {
        var args = new RenderArgs<OutboxRecord>(documentSerializer, BsonSerializer.SerializerRegistry);
        var id = new OutboxRecordId { PartitionKey = "partition", MessageId = "msg-1" };

        BsonDocument Render(FilterDefinition<OutboxRecord> filter, UpdateDefinition<OutboxRecord> update, IndexKeysDefinition<OutboxRecord> indexKeys) => new()
        {
            { "filter", filter.Render(args) },
            { "update", update.Render(args) },
            { "indexKeys", indexKeys.Render(args) }
        };

        return Task.FromResult(new BsonDocument
        {
            {
                "linq", Render(
                    Builders<OutboxRecord>.Filter.Eq(record => record.Id, id),
                    Builders<OutboxRecord>.Update.Set(record => record.TransportOperations, []).CurrentDate(record => record.Dispatched),
                    Builders<OutboxRecord>.IndexKeys.Ascending(record => record.Dispatched))
            },
            { "nativeAot", Render(OutboxNativeAot.ByOutboxRecordId(id), OutboxNativeAot.SetAsDispatchedUpdate(), OutboxNativeAot.CleanupIndexKeys()) }
        }.ToBson());
    }

    static void Configure(bool simulateNativeAot)
    {
        if (simulateNativeAot)
        {
            NativeAotSimulation.Enable();
        }
    }

    static async Task<byte[]> Exercise(string? connectionString, bool includeLegacy = true, Func<BsonDocument>? afterRegistration = null)
    {
        var result = new BsonDocument { { "usesDefaultClassMap", OutboxStorage.RegisterOutboxClassMappings() } };
        if (afterRegistration is not null)
        {
            result["afterRegistration"] = afterRegistration();
        }

        using var client = string.IsNullOrWhiteSpace(connectionString) ? new MongoClient() : new MongoClient(connectionString);
        var databaseName = $"Test_{Guid.NewGuid():N}";
        string CollectionNamingConvention(Type type) => type.Name.ToLower(CultureInfo.InvariantCulture);

        try
        {
            var collection = client.GetDatabase(databaseName).GetCollection<BsonDocument>(CollectionNamingConvention(typeof(OutboxRecord)));
            result["cleanupIndexKey"] = await Capture(async cancellationToken =>
            {
                await OutboxInstaller.CreateInfrastructureForOutboxTypes(client, databaseName, MongoPersistence.DefaultDatabaseSettings,
                    CollectionNamingConvention, MongoPersistence.DefaultCollectionSettings, TimeSpan.FromHours(1), cancellationToken);
                var indexes = await (await collection.Indexes.ListAsync(cancellationToken)).ToListAsync(cancellationToken);
                return indexes.Find(index => index["name"] == OutboxInstaller.OutboxCleanupIndexName)?["key"] ?? BsonNull.Value;
            });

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

            var byStructuredId = new BsonDocument("_id.mid", "msg-1");
            var byShortStructuredId = new BsonDocument("_id.m", "msg-1");
            var storedFilter = new BsonDocument("$or", new BsonArray { byStructuredId, byShortStructuredId });

            result["stored"] = await collection.Find(storedFilter).SingleAsync();
            result["received"] = await Capture(async cancellationToken => Describe(await persister.Get("msg-1", context, cancellationToken)));
            result["dispatchError"] = await CaptureError(cancellationToken => persister.SetAsDispatched("msg-1", context, cancellationToken));
            result["dispatched"] = await collection.Find(storedFilter).SingleAsync();
            result["receivedAfterDispatch"] = await Capture(async cancellationToken => Describe(await persister.Get("msg-1", context, cancellationToken)));

            if (includeLegacy)
            {
                await collection.InsertOneAsync(LegacyDocument("legacy-1"));
                result["legacyReceived"] = await Capture(async cancellationToken => Describe(await persister.Get("legacy-1", context, cancellationToken)));
                await persister.SetAsDispatched("legacy-1", context);
                result["legacyDispatched"] = await collection.Find(new BsonDocument("_id", "legacy-1")).SingleAsync();
            }

            result["selected"] = SelectedSerializers();
            return result.ToBson();
        }
        finally
        {
            await client.DropDatabaseAsync(databaseName);
        }
    }

    static BsonDocument LegacyDocument(string messageId) => new()
    {
        { "_id", messageId },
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

    static BsonValue Describe(OutboxMessage? message)
    {
        if (message is null)
        {
            return BsonNull.Value;
        }

        var description = new BsonDocument("operations", message.TransportOperations.Length);
        var operation = message.TransportOperations.FirstOrDefault();
        if (operation is not null)
        {
            description["messageId"] = operation.MessageId;
            description["body"] = Encoding.UTF8.GetString(operation.Body.Span);
            description["option"] = operation.Options is { } options && options.TryGetValue("option", out var option) ? option : BsonNull.Value;
            description["header"] = operation.Headers is { } headers && headers.TryGetValue("header", out var header) ? header : BsonNull.Value;
        }

        return description;
    }

    static BsonDocument SelectedSerializers()
    {
        var outboxRecordMap = RegisteredClassMap(typeof(OutboxRecord));
        var operationMap = RegisteredClassMap(typeof(StorageTransportOperation));
        return new BsonDocument
        {
            { "OutboxRecord", Selected(BsonSerializer.LookupSerializer<OutboxRecord>) },
            { "OutboxRecordId", Selected(BsonSerializer.LookupSerializer<OutboxRecordId>) },
            { "StorageTransportOperation", Selected(BsonSerializer.LookupSerializer<StorageTransportOperation>) },
            { "StorageTransportOperation[]", Selected(BsonSerializer.LookupSerializer<StorageTransportOperation[]>) },
            { "DateTime?", Selected(BsonSerializer.LookupSerializer<DateTime?>) },
            { "ReadOnlyMemory<byte>", Selected(BsonSerializer.LookupSerializer<ReadOnlyMemory<byte>>) },
            { "OutboxRecord.Id", Selected(() => outboxRecordMap.GetMemberMap(nameof(OutboxRecord.Id)).GetSerializer()) },
            { "OutboxRecord.Dispatched", Selected(() => outboxRecordMap.GetMemberMap(nameof(OutboxRecord.Dispatched)).GetSerializer()) },
            { "OutboxRecord.TransportOperations", Selected(() => outboxRecordMap.GetMemberMap(nameof(OutboxRecord.TransportOperations)).GetSerializer()) },
            { "StorageTransportOperation.Body", Selected(() => operationMap.GetMemberMap(nameof(StorageTransportOperation.Body)).GetSerializer()) },
            { "StorageTransportOperation.Options", Selected(() => operationMap.GetMemberMap(nameof(StorageTransportOperation.Options)).GetSerializer()) },
            { "StorageTransportOperation.Headers", Selected(() => operationMap.GetMemberMap(nameof(StorageTransportOperation.Headers)).GetSerializer()) }
        };

        static string Selected(Func<IBsonSerializer> lookup)
        {
            try
            {
                return lookup().GetType().Name;
            }
            catch (Exception ex)
            {
                return $"error: {ex.GetType().Name}";
            }
        }
    }

    // LookupClassMap would create a new class map for a registered map that is not frozen yet.
    static BsonClassMap RegisteredClassMap(Type type) => BsonClassMap.GetRegisteredClassMaps().Single(classMap => classMap.ClassType == type);

    static async Task<BsonValue> Capture(Func<CancellationToken, Task<BsonValue>> action)
    {
        try
        {
            return await action(CancellationToken.None);
        }
        catch (Exception ex)
        {
            return new BsonDocument("error", ex.GetType().FullName);
        }
    }

    static async Task<BsonValue> CaptureError(Func<CancellationToken, Task> action)
    {
        try
        {
            await action(CancellationToken.None);
            return BsonNull.Value;
        }
        catch (Exception ex)
        {
            return ex.GetType().FullName;
        }
    }

    sealed class ApplicationProvider(Type type, IBsonSerializer serializer) : IBsonSerializationProvider
    {
        public IBsonSerializer? GetSerializer(Type requestedType) => requestedType == type ? serializer : null;
    }

    public sealed class IdAndBodyOperationSerializer : SerializerBase<StorageTransportOperation>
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

    public sealed class Base64BodySerializer : SerializerBase<ReadOnlyMemory<byte>>
    {
        public override ReadOnlyMemory<byte> Deserialize(BsonDeserializationContext context, BsonDeserializationArgs args) =>
            Convert.FromBase64String(context.Reader.ReadString());

        public override void Serialize(BsonSerializationContext context, BsonSerializationArgs args, ReadOnlyMemory<byte> value) =>
            context.Writer.WriteString(Convert.ToBase64String(value.Span));
    }

    public sealed class MarkedNullableDateSerializer : SerializerBase<DateTime?>
    {
        public override DateTime? Deserialize(BsonDeserializationContext context, BsonDeserializationArgs args)
        {
            var bsonType = context.Reader.GetCurrentBsonType();
            if (bsonType == BsonType.String)
            {
                _ = context.Reader.ReadString();
                return null;
            }

            if (bsonType == BsonType.Null)
            {
                context.Reader.ReadNull();
                return null;
            }

            return DateTimeSerializer.UtcInstance.Deserialize(context, args);
        }

        public override void Serialize(BsonSerializationContext context, BsonSerializationArgs args, DateTime? value)
        {
            if (value is null)
            {
                context.Writer.WriteString(NotDispatched);
                return;
            }

            DateTimeSerializer.UtcInstance.Serialize(context, args, value.Value);
        }
    }

    // Writes the structured ID with other element names and cannot read the legacy string ID.
    public sealed class ShortNamesOutboxRecordIdSerializer : SerializerBase<OutboxRecordId>
    {
        public override OutboxRecordId Deserialize(BsonDeserializationContext context, BsonDeserializationArgs args)
        {
            context.Reader.ReadStartDocument();
            var partitionKey = context.Reader.ReadString("p");
            var messageId = context.Reader.ReadString("m");
            context.Reader.ReadEndDocument();
            return new OutboxRecordId { PartitionKey = partitionKey, MessageId = messageId };
        }

        public override void Serialize(BsonSerializationContext context, BsonSerializationArgs args, OutboxRecordId value)
        {
            context.Writer.WriteStartDocument();
            context.Writer.WriteString("p", value.PartitionKey);
            context.Writer.WriteString("m", value.MessageId);
            context.Writer.WriteEndDocument();
        }
    }

    // Only provides member serialization info, for rendering definitions.
    public class ConfigurableOutboxRecordSerializer(Dictionary<string, BsonSerializationInfo> members) : SerializerBase<OutboxRecord>, IBsonDocumentSerializer
    {
        public bool TryGetMemberSerializationInfo(string memberName, out BsonSerializationInfo serializationInfo) =>
            members.TryGetValue(memberName, out serializationInfo!);
    }

    public sealed class DictionaryOutboxRecordSerializer(Dictionary<string, BsonSerializationInfo> members) : ConfigurableOutboxRecordSerializer(members), IBsonDictionarySerializer
    {
        public DictionaryRepresentation DictionaryRepresentation => DictionaryRepresentation.Document;
        public IBsonSerializer KeySerializer => new StringSerializer();
        public IBsonSerializer ValueSerializer => BsonValueSerializer.Instance;
    }

    public sealed class OpaqueOutboxRecordSerializer : SerializerBase<OutboxRecord>;

    // Serializes the expected value type without implementing IBsonSerializer<T>.
    public sealed class NonGenericSerializer(IBsonSerializer inner) : IBsonSerializer
    {
        public Type ValueType => inner.ValueType;
        public object Deserialize(BsonDeserializationContext context, BsonDeserializationArgs args) => inner.Deserialize(context, args);
        public void Serialize(BsonSerializationContext context, BsonSerializationArgs args, object value) => inner.Serialize(context, args, value);
    }

    public sealed class ObjectValueTypeIdSerializer : IBsonSerializer<OutboxRecordId>
    {
        public Type ValueType => typeof(object);
        public OutboxRecordId Deserialize(BsonDeserializationContext context, BsonDeserializationArgs args) => throw new NotImplementedException();
        public void Serialize(BsonSerializationContext context, BsonSerializationArgs args, OutboxRecordId value) => throw new NotImplementedException();
        object IBsonSerializer.Deserialize(BsonDeserializationContext context, BsonDeserializationArgs args) => throw new NotImplementedException();
        public void Serialize(BsonSerializationContext context, BsonSerializationArgs args, object value) => throw new NotImplementedException();
    }

    // Stores Dispatched in a nested document and reports it through BsonSerializationInfo.ElementPath.
    public sealed class NestedDispatchedOutboxRecordSerializer(bool resolvesDispatched) : SerializerBase<OutboxRecord>, IBsonDocumentSerializer
    {
        static IBsonSerializer<OutboxRecordId> IdSerializer => BsonSerializer.LookupSerializer<OutboxRecordId>();
        static IBsonSerializer<DateTime?> DispatchedSerializer => BsonSerializer.LookupSerializer<DateTime?>();
        static IBsonSerializer<StorageTransportOperation[]> OperationsSerializer => BsonSerializer.LookupSerializer<StorageTransportOperation[]>();

        public override OutboxRecord Deserialize(BsonDeserializationContext context, BsonDeserializationArgs args)
        {
            OutboxRecordId id = default;
            DateTime? dispatched = null;
            StorageTransportOperation[]? operations = null;

            var reader = context.Reader;
            reader.ReadStartDocument();
            while (reader.ReadBsonType() != BsonType.EndOfDocument)
            {
                switch (reader.ReadName())
                {
                    case "_id":
                        id = IdSerializer.Deserialize(context);
                        break;
                    case "meta":
                        reader.ReadStartDocument();
                        reader.ReadName("dispatched");
                        dispatched = DispatchedSerializer.Deserialize(context);
                        reader.ReadEndDocument();
                        break;
                    case "ops":
                        operations = OperationsSerializer.Deserialize(context);
                        break;
                    default:
                        reader.SkipValue();
                        break;
                }
            }
            reader.ReadEndDocument();

            return new OutboxRecord { Id = id, Dispatched = dispatched, TransportOperations = operations };
        }

        public override void Serialize(BsonSerializationContext context, BsonSerializationArgs args, OutboxRecord value)
        {
            var writer = context.Writer;
            writer.WriteStartDocument();
            writer.WriteName("_id");
            IdSerializer.Serialize(context, value.Id);
            writer.WriteName("meta");
            writer.WriteStartDocument();
            writer.WriteName("dispatched");
            DispatchedSerializer.Serialize(context, value.Dispatched);
            writer.WriteEndDocument();
            writer.WriteName("ops");
            OperationsSerializer.Serialize(context, value.TransportOperations!);
            writer.WriteEndDocument();
        }

        public bool TryGetMemberSerializationInfo(string memberName, out BsonSerializationInfo serializationInfo)
        {
            switch (memberName)
            {
                case nameof(OutboxRecord.Id):
                    serializationInfo = new BsonSerializationInfo("_id", IdSerializer, typeof(OutboxRecordId));
                    return true;
                case nameof(OutboxRecord.Dispatched) when resolvesDispatched:
                    serializationInfo = BsonSerializationInfo.CreateWithPath(["meta", "dispatched"], DispatchedSerializer, typeof(DateTime?));
                    return true;
                case nameof(OutboxRecord.TransportOperations):
                    serializationInfo = new BsonSerializationInfo("ops", OperationsSerializer, typeof(StorageTransportOperation[]));
                    return true;
                default:
                    serializationInfo = null!;
                    return false;
            }
        }
    }
}
