namespace NServiceBus.Storage.MongoDB.Tests;

using System;
using System.Linq;
using global::MongoDB.Bson.Serialization;
using global::MongoDB.Bson.Serialization.Serializers;
using NUnit.Framework;

[TestFixture]
public class OutboxSerializationProviderTests
{
    [Test]
    public void Should_build_the_general_member_types()
    {
        var provider = new OutboxSerializationProvider();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(provider.GetSerializer(typeof(DateTime?), BsonSerializer.SerializerRegistry), Is.InstanceOf<NullableSerializer<DateTime>>());
            Assert.That(provider.GetSerializer(typeof(ReadOnlyMemory<byte>), BsonSerializer.SerializerRegistry), Is.InstanceOf<ReadonlyMemorySerializer<byte>>());
            Assert.That(provider.GetSerializer(typeof(StorageTransportOperation[]), BsonSerializer.SerializerRegistry), Is.InstanceOf<ArraySerializer<StorageTransportOperation>>());
            Assert.That(provider.GetSerializer(typeof(string), BsonSerializer.SerializerRegistry), Is.Null);
        }
    }

    [Test]
    public void Should_build_class_map_serializers_from_the_registered_class_maps()
    {
        _ = OutboxStorage.RegisterOutboxClassMappings();
        var provider = new OutboxSerializationProvider();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(provider.GetSerializer(typeof(OutboxRecord), BsonSerializer.SerializerRegistry), Is.InstanceOf<BsonClassMapSerializer<OutboxRecord>>());
            Assert.That(provider.GetSerializer(typeof(OutboxRecordId), BsonSerializer.SerializerRegistry), Is.InstanceOf<BsonClassMapSerializer<OutboxRecordId>>());
            Assert.That(provider.GetSerializer(typeof(StorageTransportOperation), BsonSerializer.SerializerRegistry), Is.InstanceOf<BsonClassMapSerializer<StorageTransportOperation>>());
            Assert.That(BsonClassMap.GetRegisteredClassMaps().Where(classMap => OutboxSerializationProvider.IsOutboxClassMapType(classMap.ClassType)).Select(classMap => classMap.IsFrozen),
                Is.EqualTo(new[] { true, true, true }));
        }
    }
}
