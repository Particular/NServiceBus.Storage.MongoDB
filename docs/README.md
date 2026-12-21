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

When `RuntimeFeature.IsDynamicCodeSupported` is true, the outbox registers its class maps with `AutoMap` followed by its own member overrides, the driver's default serialization providers build the serializers, and LINQ expressions define the filters, updates and the cleanup index.

When dynamic code is not supported, as under Native AOT, the default providers cannot build these serializers through `MakeGenericType`, and the driver's LINQ translation fails. The outbox then takes a separate path in `OutboxNativeAot`:

- It registers a process-wide serialization provider for `OutboxRecord`, `OutboxRecordId`, `StorageTransportOperation`, `StorageTransportOperation[]`, `DateTime?` and `ReadOnlyMemory<byte>`.
- It registers the same class maps and freezes the registered maps at endpoint start, so that `BsonClassMap.LookupClassMap` does not build new ones through `MakeGenericType`.
- It resolves element names, including `BsonSerializationInfo.ElementPath`, through the registered `OutboxRecord` serializer. It throws `NotSupportedException` when that serializer provides no serialization info for a member or serializes the member as another type.

That path does not support these extension points:

- Application serialization providers for the six types. The registry asks the most recently registered provider first, so it uses the outbox provider. A serializer registered with `BsonSerializer.RegisterSerializer` takes precedence, because the registry asks providers only for types without a registered serializer.
- Changes to the outbox class maps after endpoint start, because the maps are frozen.

The outbox provider also answers `DateTime?` and `ReadOnlyMemory<byte>` for application types.

Setting the environment variable `NServiceBusStorageMongoDB_SimulateNativeAot` to `true` runs the unit tests in the default load context on the Native AOT path. The isolated outbox serialization tests run both paths.

#### Outbox Transaction

Outbox transactions are a wrapper around `StorageSession`, taking control of the session's commit and dispose actions.

## Upstream contracts

- [NServiceBus: for downstream components](https://github.com/Particular/NServiceBus/blob/master/docs/README.md#for-downstream-components) — contracts Core documents for downstream components

## Decisions and rationale

- [Architecture and design decisions](decisions/)

### Decisions recorded in pull requests

- Use a structured document ID to deduplicate per endpoint by default without an additional unique index — [#799](https://github.com/Particular/NServiceBus.Storage.MongoDB/pull/799)

Keep this index current when a canonical source is added, replaced, or retired; link, do not copy.
