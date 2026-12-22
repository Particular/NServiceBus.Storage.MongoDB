# Outbox

## Cleanup

Outbox cleanup is performed using a [time to live index](https://docs.mongodb.com/manual/core/index-ttl/). The index is created, or in the case of a changed TTL value recreated, on startup.

## Outbox Serialization

When `RuntimeFeature.IsDynamicCodeSupported` is true, the outbox registers its class maps with `AutoMap` followed by its own member overrides, and LINQ expressions define the filters, updates and the cleanup index. The outbox registers no serialization provider on this path. The driver's serializer registry selects each serializer: a serializer registered with `BsonSerializer.RegisterSerializer`, otherwise the first serialization provider that returns one. The registry asks the most recently registered provider first and the driver's default providers last, and caches the selected serializer for each type.

When dynamic code is not supported, as under Native AOT, the default providers cannot build these serializers through `MakeGenericType`, and the driver's LINQ translation fails. The outbox then takes a separate path in `OutboxNativeAot`:

- It registers a serialization provider for `OutboxRecord`, `OutboxRecordId`, `StorageTransportOperation`, `StorageTransportOperation[]`, `DateTime?` and `ReadOnlyMemory<byte>`.
- It registers the same class maps and freezes the registered maps at endpoint start, so that `BsonClassMap.LookupClassMap` does not build new ones through `MakeGenericType`.
- It resolves element names through the registered `OutboxRecord` serializer, which must implement `IBsonDocumentSerializer`, must not be an `IBsonDictionarySerializer`, and must provide serialization info for the member. It joins the segments of `BsonSerializationInfo.ElementPath` with dots.

The fields have different serializer requirements:

- `Id` in the record filter and `TransportOperations` in the dispatch update are typed fields. The member serializer must implement `IBsonSerializer<OutboxRecordId>` or `IBsonSerializer<StorageTransportOperation[]>` and report that type as its `ValueType`. A non-generic serializer that reports the expected `ValueType` is rejected.
- `Dispatched` in the `$currentDate` update and the cleanup index is untyped. Only its element name is used, so any member serializer is accepted.

The outbox throws `NotSupportedException` when it cannot resolve an element name or a typed field's serializer does not meet these requirements.

The registry asks the most recently registered provider first and caches the first serializer selected for each type. For the six types this means:

- The outbox provider takes precedence over application providers registered before it, for each type that has not been looked up yet.
- A serializer that is already cached stays selected, including one registered with `BsonSerializer.RegisterSerializer`.
- A provider registered after the outbox provider, even after endpoint start, is asked first for each type that has not been looked up yet.

The selected serializer can therefore depend on registration order and on earlier lookups. When one of the six types requires a custom representation, register its serializer with `BsonSerializer.RegisterSerializer` before endpoint start. The outbox provider also answers `DateTime?` and `ReadOnlyMemory<byte>` for application types. Changes to the outbox class maps after endpoint start are not supported, because the maps are frozen.

Setting the environment variable `NServiceBusStorageMongoDB_SimulateNativeAot` to `true` runs the unit tests in the default load context on the Native AOT path. The isolated outbox serialization tests run both paths. A scenario that applies to one path runs only on it, such as application providers on the JIT path and the rejections on the Native AOT path.

## Outbox Transaction

Outbox transactions are a wrapper around `StorageSession`, taking control of the session's commit and dispose actions.
