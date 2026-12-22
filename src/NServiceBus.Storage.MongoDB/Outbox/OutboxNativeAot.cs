namespace NServiceBus.Storage.MongoDB;

using System;
using System.Diagnostics.CodeAnalysis;
using global::MongoDB.Bson.Serialization;
using global::MongoDB.Driver;

// The outbox paths taken when RuntimeFeature.IsDynamicCodeSupported is false; docs/outbox.md#outbox-serialization lists what they do not support.
static class OutboxNativeAot
{
    // Set only by tests, to run these paths under the JIT.
    internal static bool ForceForTesting;

    // AutoMap discovers the members through reflection, and the LINQ expressions that reference them are not compiled under Native AOT.
    [DynamicDependency(DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.PublicProperties, typeof(OutboxRecord))]
    [DynamicDependency(DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.PublicProperties, typeof(OutboxRecordId))]
    [DynamicDependency(DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.PublicProperties, typeof(StorageTransportOperation))]
    public static bool RegisterOutboxClassMappings(Func<bool> registerClassMaps)
    {
        // OutboxRecordIdSerializer can look up the OutboxRecordId serializer while the OutboxRecord class map is registered.
        _ = OutboxSerializationProvider.EnsureRegistered();

        var usesDefaultClassMap = registerClassMaps();

        // A registered class map that is not frozen makes LookupClassMap build a new one through MakeGenericType.
        foreach (var classMap in BsonClassMap.GetRegisteredClassMaps())
        {
            if (OutboxSerializationProvider.IsOutboxClassMapType(classMap.ClassType))
            {
                _ = classMap.Freeze();
            }
        }

        return usesDefaultClassMap;
    }

    public static FilterDefinition<OutboxRecord> ByOutboxRecordId(OutboxRecordId outboxRecordId) =>
        Builders<OutboxRecord>.Filter.Eq(new OutboxRecordField<OutboxRecordId>(nameof(OutboxRecord.Id)), outboxRecordId);

    public static UpdateDefinition<OutboxRecord> SetAsDispatchedUpdate() =>
        Builders<OutboxRecord>.Update
            .Set(new OutboxRecordField<StorageTransportOperation[]>(nameof(OutboxRecord.TransportOperations)), [])
            .CurrentDate(new OutboxRecordField(nameof(OutboxRecord.Dispatched)));

    public static IndexKeysDefinition<OutboxRecord> CleanupIndexKeys() =>
        Builders<OutboxRecord>.IndexKeys.Ascending(new OutboxRecordField(nameof(OutboxRecord.Dispatched)));
}
