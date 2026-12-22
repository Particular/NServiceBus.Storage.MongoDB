namespace NServiceBus.Storage.MongoDB;

using System;
using System.Threading;
using global::MongoDB.Bson.Serialization;
using global::MongoDB.Bson.Serialization.Serializers;

// The driver's default providers build these through MakeGenericType. Registered later, this provider is asked before application providers.
sealed class OutboxSerializationProvider : IRegistryAwareBsonSerializationProvider
{
    public static bool EnsureRegistered()
    {
        lock (registrationLock)
        {
            if (registered)
            {
                return false;
            }

            BsonSerializer.RegisterSerializationProvider(new OutboxSerializationProvider());
            registered = true;
            return true;
        }
    }

    public static bool IsRegistered
    {
        get
        {
            lock (registrationLock)
            {
                return registered;
            }
        }
    }

    public static bool IsOutboxClassMapType(Type type) =>
        type == typeof(OutboxRecord) || type == typeof(OutboxRecordId) || type == typeof(StorageTransportOperation);

    public IBsonSerializer? GetSerializer(Type type) => GetSerializer(type, BsonSerializer.SerializerRegistry);

    public IBsonSerializer? GetSerializer(Type type, IBsonSerializerRegistry serializerRegistry)
    {
        if (type == typeof(OutboxRecord))
        {
            return new BsonClassMapSerializer<OutboxRecord>(RegisteredClassMap(type));
        }

        if (type == typeof(OutboxRecordId))
        {
            return new BsonClassMapSerializer<OutboxRecordId>(RegisteredClassMap(type));
        }

        if (type == typeof(StorageTransportOperation))
        {
            return new BsonClassMapSerializer<StorageTransportOperation>(RegisteredClassMap(type));
        }

        if (type == typeof(StorageTransportOperation[]))
        {
            return new ArraySerializer<StorageTransportOperation>(serializerRegistry);
        }

        if (type == typeof(DateTime?))
        {
            return new NullableSerializer<DateTime>(serializerRegistry);
        }

        if (type == typeof(ReadOnlyMemory<byte>))
        {
            return new ReadonlyMemorySerializer<byte>();
        }

        return null;
    }

    // BsonClassMap.LookupClassMap builds a new class map through MakeGenericType while the registered one is not frozen.
    static BsonClassMap RegisteredClassMap(Type type)
    {
        foreach (var classMap in BsonClassMap.GetRegisteredClassMaps())
        {
            if (classMap.ClassType == type)
            {
                return classMap.Freeze();
            }
        }

        throw new InvalidOperationException($"The outbox class map for '{type.FullName}' must be registered before its serializer is looked up.");
    }

    static readonly Lock registrationLock = new();
    static bool registered;
}
