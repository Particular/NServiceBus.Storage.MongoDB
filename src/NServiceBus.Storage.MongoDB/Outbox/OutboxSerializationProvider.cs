namespace NServiceBus.Storage.MongoDB;

using System;
using System.Runtime.CompilerServices;
using global::MongoDB.Bson.Serialization;
using global::MongoDB.Bson.Serialization.Serializers;

// Native AOT cannot build these serializers through MakeGenericType; the registry asks providers only for types without a registered serializer, so user registrations still win.
sealed class OutboxSerializationProvider(bool isDynamicCodeSupported) : IRegistryAwareBsonSerializationProvider
{
    public static void EnsureRegistered() => EnsureRegistered(RuntimeFeature.IsDynamicCodeSupported);

    internal static void EnsureRegistered(bool isDynamicCodeSupported)
    {
        lock (registrationLock)
        {
            if (registered)
            {
                return;
            }

            BsonSerializer.RegisterSerializationProvider(new OutboxSerializationProvider(isDynamicCodeSupported));
            registered = true;
        }
    }

    public IBsonSerializer? GetSerializer(Type type) => GetSerializer(type, BsonSerializer.SerializerRegistry);

    public IBsonSerializer? GetSerializer(Type type, IBsonSerializerRegistry serializerRegistry)
    {
        if (type == typeof(OutboxRecord))
        {
            return new BsonClassMapSerializer<OutboxRecord>(BsonClassMap.LookupClassMap(type));
        }

        if (type == typeof(OutboxRecordId))
        {
            return new BsonClassMapSerializer<OutboxRecordId>(BsonClassMap.LookupClassMap(type));
        }

        if (type == typeof(StorageTransportOperation))
        {
            return new BsonClassMapSerializer<StorageTransportOperation>(BsonClassMap.LookupClassMap(type));
        }

        if (type == typeof(StorageTransportOperation[]))
        {
            return new ArraySerializer<StorageTransportOperation>(serializerRegistry);
        }

        // The default providers build these when dynamic code is supported, which keeps user-registered providers for these general types in effect.
        if (isDynamicCodeSupported)
        {
            return null;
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

    static readonly object registrationLock = new();
    static bool registered;
}
