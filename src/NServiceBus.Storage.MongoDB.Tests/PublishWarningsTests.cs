namespace NServiceBus.Storage.MongoDB.Tests;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using NUnit.Framework;

[TestFixture]
public class PublishWarningsTests
{
    [TestCase("/_/src/NServiceBus.Core/Pipeline/Incoming/TransportReceiveToPhysicalMessageConnector.cs(195,17): Trim analysis warning IL2057: NServiceBus.TransportReceiveToPhysicalMessageConnector.DeserializeRoutingStrategy(DispatchProperties): Unrecognized value passed to the parameter 'typeName'. [/work/src/TrimmedEndpoint/TrimmedEndpoint.csproj]")]
    [TestCase("/nuget/nservicebus/10.3.0/lib/net10.0/NServiceBus.Core.dll : warning IL2057: Unrecognized value passed to the parameter 'typeName'.")]
    [TestCase("ILLink : Trim analysis warning IL2110: Assembly 'NServiceBus.Core' produced trim warnings.")]
    [TestCase("ILLink : Trim analysis warning IL2057: NServiceBus.TransportReceiveToPhysicalMessageConnector.DeserializeRoutingStrategy(DispatchProperties): Unrecognized value passed to the parameter 'typeName'.")]
    [TestCase("NServiceBus.TransportReceiveToPhysicalMessageConnector.DeserializeRoutingStrategy(DispatchProperties): Trim analysis warning IL2057: Unrecognized value passed to the parameter 'typeName'.")]
    public void Should_match_core_warnings(string line)
    {
        using (Assert.EnterMultipleScope())
        {
            Assert.That(PublishWarnings.FindCoreWarnings(line, "IL2057", "IL2110"), Is.EqualTo(new[] { line }));
            Assert.That(PublishWarnings.FindComponentWarnings(line), Is.Empty);
            Assert.That(PublishWarnings.FindDriverWarnings(line), Is.Empty);
        }
    }

    [TestCase("ILLink : Trim analysis warning IL2057: NServiceBus.Storage.MongoDB.OutboxStorage.Setup(FeatureConfigurationContext): Unrecognized value passed to the parameter 'typeName'.")]
    [TestCase("NServiceBus.Storage.MongoDB.OutboxStorage.Setup(FeatureConfigurationContext): Trim analysis warning IL2057: Unrecognized value passed to the parameter 'typeName'.")]
    [TestCase("ILLink : Trim analysis warning IL2057: NServiceBus.MongoPersistence.MongoPersistence(): Unrecognized value passed to the parameter 'typeName'.")]
    [TestCase("ILLink : Trim analysis warning IL2057: NServiceBus.TransactionalSession.MongoOpenSessionOptions.MongoOpenSessionOptions(): Unrecognized value passed to the parameter 'typeName'.")]
    [TestCase("/_/src/NServiceBus.Storage.MongoDB/Outbox/OutboxStorage.cs(42,9): Trim analysis warning IL2057: NServiceBus.Storage.MongoDB.OutboxStorage.Setup(FeatureConfigurationContext): Unrecognized value passed to the parameter 'typeName'.")]
    [TestCase("/work/NServiceBus.Core/src/NServiceBus.Storage.MongoDB.TransactionalSession/MongoOpenSessionOptions.cs(12): warning IL2026: Using member 'NServiceBus.Core' which has 'RequiresUnreferencedCodeAttribute'.")]
    [TestCase("ILLink : Trim analysis warning IL2110: Assembly 'NServiceBus.Storage.MongoDB' produced trim warnings.")]
    [TestCase("ILLink : Trim analysis warning IL2057: NServiceBus.SynchronizedStorageSessionExtensions.GetClientSession(ISynchronizedStorageSession): Unrecognized value passed to the parameter 'typeName'.")]
    [TestCaseSource(nameof(LocationlessWarningsForComponentTypesOutsideItsNamespace))]
    public void Should_match_component_warnings_only_as_component_warnings(string line)
    {
        using (Assert.EnterMultipleScope())
        {
            Assert.That(PublishWarnings.FindComponentWarnings(line), Is.EqualTo(new[] { line }));
            Assert.That(PublishWarnings.FindCoreWarnings(line, "IL2026", "IL2057", "IL2110"), Is.Empty);
        }
    }

    [TestCase("ILC : AOT analysis warning IL3050: MongoDB.Bson.Serialization.BsonClassMap.LookupClassMap(Type): Using member 'System.Type.MakeGenericType(Type[])' which has 'RequiresDynamicCodeAttribute'.")]
    [TestCase("ILLink : Trim analysis warning IL2026: MongoDB.Driver.Linq.Linq3Implementation.Reflection.QueryableMethod..cctor(): Using member 'System.Linq.Queryable.AsQueryable(IEnumerable)' which has 'RequiresUnreferencedCodeAttribute'.")]
    [TestCase("/nuget/mongodb.driver/3.14.1/lib/net6.0/MongoDB.Driver.dll : warning IL2104: Assembly 'MongoDB.Driver' produced trim warnings.")]
    [TestCase("ILC : AOT analysis warning IL3050: MongoDB.Bson.Serialization.BsonSerializer.LookupSerializer(Type): Using member 'NServiceBus.Storage.MongoDB.OutboxRecord'.")]
    public void Should_match_driver_warnings_only_as_driver_warnings(string line)
    {
        using (Assert.EnterMultipleScope())
        {
            Assert.That(PublishWarnings.FindDriverWarnings(line), Is.EqualTo(new[] { line }));
            Assert.That(PublishWarnings.FindCoreWarnings(line, "IL2026", "IL2104", "IL3050"), Is.Empty);
            Assert.That(PublishWarnings.FindComponentWarnings(line), Is.Empty);
        }
    }

    [TestCase("/work/NServiceBus.Storage.MongoDB/src/TrimmedEndpoint/Program.cs(12,1): warning IL2026: Using member 'MongoDB.Driver.Builders' which has 'RequiresUnreferencedCodeAttribute'.")]
    [TestCase("ILLink : Trim analysis warning IL2057: NServiceBus.TransactionalSession.OpenSessionOptions.OpenSessionOptions(): Unrecognized value passed to the parameter 'typeName'.")]
    [TestCase("ILLink : Trim analysis warning IL2057: NServiceBus.NotACoreType.Member(): Unrecognized value passed to the parameter 'typeName'.")]
    public void Should_not_attribute_other_warnings_to_core_or_the_component(string line)
    {
        using (Assert.EnterMultipleScope())
        {
            Assert.That(PublishWarnings.FindCoreWarnings(line, "IL2026", "IL2057"), Is.Empty);
            Assert.That(PublishWarnings.FindComponentWarnings(line), Is.Empty);
        }
    }

    static IEnumerable<string> LocationlessWarningsForComponentTypesOutsideItsNamespace() =>
        typeof(MongoPersistence).Assembly.GetTypes()
            .Where(type => !type.IsNested && !type.IsDefined(typeof(CompilerGeneratedAttribute), false)
                && type.Namespace != null && type.Namespace.StartsWith("NServiceBus", StringComparison.Ordinal)
                && type.Namespace != "NServiceBus.Storage.MongoDB" && !type.Namespace.StartsWith("NServiceBus.Storage.MongoDB.", StringComparison.Ordinal))
            .SelectMany(type => new[]
            {
                $"ILLink : Trim analysis warning IL2057: {type.FullName!.Split('`')[0]}.Member(): Unrecognized value passed to the parameter 'typeName'.",
                $"{type.FullName!.Split('`')[0]}.Member(): Trim analysis warning IL2057: Unrecognized value passed to the parameter 'typeName'."
            });
}
