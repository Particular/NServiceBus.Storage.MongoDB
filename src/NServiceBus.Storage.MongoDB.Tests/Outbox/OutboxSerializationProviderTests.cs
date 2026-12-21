namespace NServiceBus.Storage.MongoDB.Tests;

using System;
using global::MongoDB.Bson.Serialization;
using global::MongoDB.Bson.Serialization.Serializers;
using NUnit.Framework;

[TestFixture]
public class OutboxSerializationProviderTests
{
    [Test]
    public void Should_leave_general_types_to_the_default_providers_when_dynamic_code_is_supported()
    {
        var provider = new OutboxSerializationProvider(isDynamicCodeSupported: true);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(provider.GetSerializer(typeof(DateTime?), BsonSerializer.SerializerRegistry), Is.Null);
            Assert.That(provider.GetSerializer(typeof(ReadOnlyMemory<byte>), BsonSerializer.SerializerRegistry), Is.Null);
        }
    }

    [Test]
    public void Should_build_general_types_when_dynamic_code_is_not_supported()
    {
        var provider = new OutboxSerializationProvider(isDynamicCodeSupported: false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(provider.GetSerializer(typeof(DateTime?), BsonSerializer.SerializerRegistry), Is.InstanceOf<NullableSerializer<DateTime>>());
            Assert.That(provider.GetSerializer(typeof(ReadOnlyMemory<byte>), BsonSerializer.SerializerRegistry), Is.InstanceOf<ReadonlyMemorySerializer<byte>>());
        }
    }

    [Test]
    public void Should_build_outbox_types_regardless_of_dynamic_code_support([Values] bool isDynamicCodeSupported)
    {
        var provider = new OutboxSerializationProvider(isDynamicCodeSupported);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(provider.GetSerializer(typeof(StorageTransportOperation[]), BsonSerializer.SerializerRegistry), Is.InstanceOf<ArraySerializer<StorageTransportOperation>>());
            Assert.That(provider.GetSerializer(typeof(string), BsonSerializer.SerializerRegistry), Is.Null);
        }
    }
}
