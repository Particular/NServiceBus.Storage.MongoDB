namespace NServiceBus.Storage.MongoDB;

using System;
using System.Collections.Generic;
using Features;
using global::MongoDB.Bson.Serialization;
using global::MongoDB.Bson.Serialization.Options;
using global::MongoDB.Bson.Serialization.Serializers;
using global::MongoDB.Driver;
using Microsoft.Extensions.DependencyInjection;
using Outbox;

sealed class OutboxStorage : Feature
{
    public OutboxStorage()
    {
        Defaults(s => s.SetDefault(new OutboxPersistenceConfiguration { PartitionKey = s.EndpointName() }));

        Enable<SynchronizedStorage>();

        DependsOn<Outbox>();
        DependsOn<SynchronizedStorage>();
    }

    protected override void Setup(FeatureConfigurationContext context)
    {
        if (context.Settings.TryGet(SettingsKeys.UseTransactions, out bool useTransactions) && useTransactions == false)
        {
            throw new Exception(
                $"Transactions are required when the Outbox is enabled, but they have been disabled by calling 'EndpointConfiguration.UsePersistence<{nameof(MongoPersistence)}>().UseTransactions(false)'.");
        }

        var databaseName = context.Settings.Get<string>(SettingsKeys.DatabaseName);
        var collectionNamingConvention = context.Settings.Get<Func<Type, string>>(SettingsKeys.CollectionNamingConvention);
        var databaseSettings = context.Settings.Get<MongoDatabaseSettings>();
        var collectionSettings = context.Settings.Get<MongoCollectionSettings>();
        var configuration = context.Settings.Get<OutboxPersistenceConfiguration>();

        context.Services.AddSingleton<IOutboxStorage>(sp => new OutboxPersister(sp.GetRequiredService<IMongoClientProvider>().Client, configuration.PartitionKey, configuration.ReadFallbackEnabled, databaseName, databaseSettings, collectionNamingConvention, collectionSettings));

        var usesDefaultClassMap = RegisterOutboxClassMappings();

        var installerSettings = context.Settings.Get<InstallerSettings>();

        if (!installerSettings.Disabled && !installerSettings.OutboxDisabled)
        {
            context.AddInstaller<OutboxInstaller>();
        }

        context.Settings.AddStartupDiagnosticsSection("NServiceBus.Storage.MongoDB.Outbox",
            new OutboxStartupDiagnostics(usesDefaultClassMap, configuration.TimeToKeepDeduplicationData, configuration.ReadFallbackEnabled),
            StartupDiagnosticsJsonContext.Default.OutboxStartupDiagnostics);
    }

    internal static bool RegisterOutboxClassMappings()
    {
        // If any of the class maps are already registered, then we assume that the user has provided their own custom class maps
        // and treat the entire tree as custom.
        var usesDefaultClassMap = true;

        if (!TryRegisterOutboxRecordId())
        {
            usesDefaultClassMap = false;
        }

        // The default serialization provider creates class map serializers through reflection over generic types, which fails under Native AOT.
        // OutboxRecordIdSerializer looks up the OutboxRecordId serializer, so it is registered before the OutboxRecord class map.
        TryRegisterClassMapSerializer<OutboxRecordId>();

        if (!TryRegisterOutboxRecord())
        {
            usesDefaultClassMap = false;
        }

        if (!TryRegisterStorageTransportOperation())
        {
            usesDefaultClassMap = false;
        }

        TryRegisterClassMapSerializer<StorageTransportOperation>();
        TryRegisterClassMapSerializer<OutboxRecord>();

        return usesDefaultClassMap;
    }

    // Uses the registered class map, which can be the user's, and keeps any serializer that is already registered for the type.
    static void TryRegisterClassMapSerializer<T>() =>
        _ = BsonSerializer.TryRegisterSerializer(new BsonClassMapSerializer<T>(BsonClassMap.LookupClassMap(typeof(T))));

    static bool TryRegisterOutboxRecordId() => BsonClassMap.TryRegisterClassMap<OutboxRecordId>(cm =>
    {
        cm.AutoMap();
        cm.MapMember(x => x.PartitionKey).SetElementName("pk");
        cm.MapMember(x => x.MessageId).SetElementName("mid");
    });

    // Member serializers are set before AutoMap so that its conventions do not resolve them through the default serialization provider.
    static bool TryRegisterOutboxRecord() => BsonClassMap.TryRegisterClassMap<OutboxRecord>(cm =>
    {
        cm.MapIdMember(x => x.Id).SetSerializer(new OutboxRecordIdSerializer());
        cm.MapMember(x => x.Dispatched).SetSerializer(new NullableSerializer<DateTime>(BsonSerializer.SerializerRegistry));
        cm.MapMember(x => x.TransportOperations).SetSerializer(new ArraySerializer<StorageTransportOperation>(BsonSerializer.SerializerRegistry));
        cm.AutoMap();
    });

    static bool TryRegisterStorageTransportOperation() => BsonClassMap.TryRegisterClassMap<StorageTransportOperation>(cm =>
    {
        cm.MapMember(c => c.MessageId);
        cm.MapMember(c => c.Options)
            .SetSerializer(new DictionaryInterfaceImplementerSerializer<Dictionary<string, string>>(DictionaryRepresentation.ArrayOfDocuments));
        cm.MapMember(c => c.Body).SetSerializer(new ReadonlyMemorySerializer<byte>());
        cm.MapMember(c => c.Headers)
            .SetSerializer(new DictionaryInterfaceImplementerSerializer<Dictionary<string, string>>(DictionaryRepresentation.ArrayOfDocuments));
        cm.AutoMap();
    });
}