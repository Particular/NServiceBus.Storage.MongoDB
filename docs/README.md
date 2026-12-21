# Engineering context

## About this repository

This repository implements MongoDB persistence for NServiceBus sagas and the Outbox.

- `src/` — persistence, Transactional Session integration, and tests
- `.github/workflows/` — CI pipelines

## Start here

- [MongoDB persistence documentation](https://docs.particular.net/persistence/mongodb/): supported versions, configuration, and usage.
- [Contributing guidance](../CONTRIBUTING.md): how to contribute changes.

## Architecture and design

- [MongoDB Transactions](#mongodb-transactions) and [MongoDB Server Sessions](#mongodb-server-sessions): why the persister uses transactions and sessions.
- [Sagas](#sagas): collection naming and optimistic concurrency.
- [Outbox](#outbox): cleanup and transaction handling.

### MongoDB Transactions

By default the Saga and Outbox implementations utilize [MongoDB transactions](https://docs.mongodb.com/manual/core/transactions/), which is only supported in MongoDB server version 4.0 or greater and cannot be used in all configurations of MongoDB server. MongoDB transactions rely on the MongoDB server sessions feature.

### MongoDB Server Sessions

The Saga and Outbox implementations are built around [MongoDB server sessions](https://www.mongodb.com/docs/manual/reference/server-sessions/). MongoDB sessions were introduced in MongoDB server version 3.6, however version 3.6 can only be used by this package when the user configures the package to disable use of transactions.

### Initialization

A default `MongoClient`, which by default targets `mongodb://localhost:27017/`, will be used unless a `IMongoClient` is provided by the user.

### Sagas

#### Collection Naming

By default collections will be named after the saga data type `Name` property in lower case. To support the `NServiceBus.MongoDB` project, which uses the unaltered saga data types `Name` property, the collection naming convention can be overridden.

For example: a saga class named `SampleSaga` will result in a MongoDB collection named `samplesaga`.

#### Version Element

MongoDB does not provide built-in concurrency control. An incrementing integer version number, combined with filters during document updates, is used to implement a concurrency control system.

MongoDB stores documents in the BSON format. The version is stored as a BSON element that is added and updated on the objects BSON serialized document before operations are sent to the server.

By default the version element name is `_version`.

When a saga data is retrieved, the version element's current value is recorded in the `SynchronizedStorageSession`. When the saga data is later updated the element value is incremented by one, and a filter is used to perform the update which matches the original version value. If the document is not found and no update operation has occurred the persister will throw an exception indicating concurrency control has been triggered.

In order to support compatibility with the `NServiceBus.MongoDB` and `NServiceBus.Persistence.MongoDB` projects, the version element name can be overridden to match the appropriate version element name used by those projects.

### Serialization

For saga data types the BSON serializer has been configured to ignore missing properties on the target C# class. This allows saga data types to drop properties without errors, including allowing backwards compatibility with the `NServiceBus.MongoDB` and `NServiceBus.Persistence.MongoDB` community projects.

### Outbox

#### Cleanup

Outbox cleanup is performed using a [time to live index](https://docs.mongodb.com/manual/core/index-ttl/). The index is created, or in the case of a changed TTL value recreated, on startup.

#### Outbox Serialization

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

#### Outbox Transaction

Outbox transactions are a wrapper around `StorageSession`, taking control of the session's commit and dispose actions.

## Upstream contracts

- [NServiceBus: for downstream components](https://github.com/Particular/NServiceBus/blob/master/docs/README.md#for-downstream-components) — contracts Core documents for downstream components

## Decisions and rationale

- [Architecture and design decisions](decisions/)

### Decisions recorded in pull requests

- Use a structured document ID to deduplicate per endpoint by default without an additional unique index — [#799](https://github.com/Particular/NServiceBus.Storage.MongoDB/pull/799)

Keep this index current when a canonical source is added, replaced, or retired; link, do not copy.
