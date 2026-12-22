namespace NServiceBus.Storage.MongoDB;

using System;
using global::MongoDB.Bson.Serialization;
using global::MongoDB.Driver;

// Resolves the element name through the collection's document serializer like the driver's LINQ field translator, which needs dynamic code.
sealed class OutboxRecordField(string memberName) : FieldDefinition<OutboxRecord>
{
    public override RenderedFieldDefinition Render(RenderArgs<OutboxRecord> args)
    {
        var serializationInfo = Resolve(memberName, args.DocumentSerializer);
        return new RenderedFieldDefinition(ElementName(serializationInfo), serializationInfo.Serializer);
    }

    internal static BsonSerializationInfo Resolve(string memberName, IBsonSerializer<OutboxRecord> documentSerializer)
    {
        if (documentSerializer is IBsonDictionarySerializer
            || documentSerializer is not IBsonDocumentSerializer memberSerializer
            || !memberSerializer.TryGetMemberSerializationInfo(memberName, out var serializationInfo))
        {
            throw new NotSupportedException(
                $"The outbox cannot resolve the element name of '{nameof(OutboxRecord)}.{memberName}' because its serializer '{documentSerializer.GetType().FullName}' does not provide serialization info for that member.");
        }

        return serializationInfo;
    }

    internal static string ElementName(BsonSerializationInfo serializationInfo) =>
        serializationInfo.ElementPath is { } elementPath ? string.Join('.', elementPath) : serializationInfo.ElementName;
}

sealed class OutboxRecordField<TField>(string memberName) : FieldDefinition<OutboxRecord, TField>
{
    public override RenderedFieldDefinition<TField> Render(RenderArgs<OutboxRecord> args)
    {
        var serializationInfo = OutboxRecordField.Resolve(memberName, args.DocumentSerializer);

        // LINQ converts other member serializers through reflection over generic types, which needs dynamic code.
        if (serializationInfo.Serializer is not IBsonSerializer<TField> serializer || serializer.ValueType != typeof(TField))
        {
            throw new NotSupportedException(
                $"The outbox cannot use the serializer '{serializationInfo.Serializer.GetType().FullName}' for '{nameof(OutboxRecord)}.{memberName}' when dynamic code is not supported, because it does not serialize '{typeof(TField).FullName}'.");
        }

        return new RenderedFieldDefinition<TField>(OutboxRecordField.ElementName(serializationInfo), serializer, serializer, serializer);
    }
}
