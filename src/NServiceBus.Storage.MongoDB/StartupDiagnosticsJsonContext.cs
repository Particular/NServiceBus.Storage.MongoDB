namespace NServiceBus.Storage.MongoDB;

using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

record SagaStartupDiagnostics(string VersionElement, IReadOnlyCollection<SagaStorage.MappingMetadata> ClassMappings);

record OutboxStartupDiagnostics(bool UsesDefaultClassMap, TimeSpan TimeToKeepDeduplicationData, bool UsesReadFallback);

record StorageSessionStartupDiagnostics(bool UseTransaction);

[JsonSerializable(typeof(SagaStartupDiagnostics))]
[JsonSerializable(typeof(OutboxStartupDiagnostics))]
[JsonSerializable(typeof(StorageSessionStartupDiagnostics))]
sealed partial class StartupDiagnosticsJsonContext : JsonSerializerContext;
